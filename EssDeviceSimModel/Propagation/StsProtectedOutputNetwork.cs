using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Pv;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    public sealed class StsOutputStorageSnapshot
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public double Soc { get; init; }
        public double EnergyKwh { get; init; }
        public double ChargePowerKw { get; init; }
        public double DischargePowerKw { get; init; }
        public bool GridFormingActive { get; init; }
        public bool GridFormingEnabled { get; init; }
    }

    public sealed record StsProtectedOutputSnapshot
    {
        public string BusId { get; init; } = "";
        public string Name { get; init; } = "";
        public bool OutputBusEnergized { get; init; }
        public bool LocalGridFormingActive { get; init; }
        /// <summary>AConnected / BConnected / LocalGridForming / DeEnergized。</summary>
        public string SupplyMode { get; init; } = "DeEnergized";
        public double LineVoltageV { get; init; }
        public double FrequencyHz { get; init; }
        public double LoadActivePowerKw { get; init; }
        public double LoadReactivePowerKvar { get; init; }
        public double ServedLoadActivePowerKw { get; init; }
        public double ServedLoadReactivePowerKvar { get; init; }
        public double UnservedLoadActivePowerKw { get; init; }
        public double UnservedLoadReactivePowerKvar { get; init; }
        public double PvAvailableActivePowerKw { get; init; }
        public double PvUsedActivePowerKw { get; init; }
        public double PvCurtailedActivePowerKw { get; init; }
        public double PvReactivePowerKvar { get; init; }
        public double StorageChargePowerKw { get; init; }
        public double StorageDischargePowerKw { get; init; }
        /// <summary>受保护网络与 STS 输入侧的有功交换需求：正=从所选输入吸收，负=经 STS 反送。</summary>
        public double NetExchangeActivePowerKw { get; init; }
        public double NetExchangeReactivePowerKvar { get; init; }
        public double TotalStorageEnergyKwh { get; init; }
        public double TotalStorageRatedEnergyKwh { get; init; }
        public double WeightedSoc { get; init; }
        public IReadOnlyList<StsOutputStorageSnapshot> Storages { get; init; } = Array.Empty<StsOutputStorageSnapshot>();
    }

    /// <summary>
    /// STS 输出侧的小型受保护交流网络。稳态计算中：
    /// - 与外部输入接通时按所选母线电压/频率运行，PV 与负载及储能净差额经 STS 交换；
    /// - 外部输入均不可用时，由具备构网许可且有可用 SOC 的储能建立额定电压/频率，
    ///   PV 先供负载，富余给储能充电或限发，不足由储能放电，再不足按负载未供电处理。
    /// 储能能量按 SOC 窗口和充放电效率积分，不使用固定负载标量替代。
    /// </summary>
    public sealed class StsProtectedOutputNetwork
    {
        private readonly StsProtectedOutputNetworkConfig _config;
        private readonly StsVoltageProfile _profile;
        private readonly List<PvUnitDevice> _pvDevices;
        private readonly List<StorageState> _storages;

        internal StsProtectedOutputNetwork(
            StsProtectedOutputNetworkConfig config,
            StsVoltageProfile profile)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            if (!double.IsFinite(profile.NominalLineVoltageV) || profile.NominalLineVoltageV <= 1)
                throw new ArgumentException("STS 电压档案无效", nameof(profile));
            if (config.Loads == null || config.PvUnits == null || config.Storages == null)
                throw new ArgumentException("受保护输出网络资产列表不能为空", nameof(config));

            int index = 0;
            _pvDevices = new List<PvUnitDevice>();
            foreach (var pv in config.PvUnits)
            {
                if (pv == null || string.IsNullOrWhiteSpace(pv.Id))
                    throw new ArgumentException("受保护输出网络存在缺少 Id 的光伏资产", nameof(config));
                index++;
                var device = PvUnitDevice.FromRuntime($"sts_pv_{pv.Id}_{index}", pv.Unit);
                _pvDevices.Add(device);
            }

            _storages = new List<StorageState>();
            foreach (var storage in config.Storages)
            {
                if (storage == null || string.IsNullOrWhiteSpace(storage.Id))
                    throw new ArgumentException("受保护输出网络存在缺少 Id 的储能资产", nameof(config));
                _storages.Add(new StorageState(storage));
            }

            LastSnapshot = BuildSnapshot(
                mode: "DeEnergized", energized: false, localGf: false,
                voltage: 0, frequency: 0,
                pvAvailable: 0, pvUsed: 0, pvQ: 0,
                charge: 0, discharge: 0,
                netP: 0, netQ: 0,
                servedP: 0, servedQ: 0,
                unservedP: SumLoadActive(),
                unservedQ: SumLoadReactive());
        }

        public StsProtectedOutputNetworkConfig Config => _config;
        public StsProtectedOutputSnapshot LastSnapshot { get; private set; }
        public IReadOnlyList<PvUnitDevice> PvDevices => _pvDevices;
        public bool HasGridFormingStorage =>
            _storages.Any(s => s.CanEstablishVoltage());

        /// <summary>
        /// 只预测“若现在把受保护输出接到一个同档外部电源”时的净有功/无功需求（含本地 PV 与储能计划），
        /// 不修改 SOC、不推进设备。供柴油机 B 区容量准入等上游协调器核算。
        /// </summary>
        public StsProtectedOutputSnapshot PredictGridExchange()
        {
            return CommitGridConnected(
                StsSourceId.A,
                _profile.NominalLineVoltageV,
                _profile.NominalFrequencyHz,
                TimeSpan.Zero,
                commit: false);
        }

        /// <summary>用本周期受保护母线状态推进各光伏单元，得到其交流侧可用功率。</summary>
        internal void PreparePhotovoltaics(
            DateTime simTime, TimeSpan elapsed, bool busEnergized, double voltageV, double frequencyHz)
        {
            if (!busEnergized || voltageV <= 1 || frequencyHz <= 1)
            {
                foreach (var pv in _pvDevices)
                {
                    pv.UpdateGridState(0, 0, false);
                    pv.Update(simTime, elapsed);
                }
                return;
            }
            foreach (var pv in _pvDevices)
            {
                pv.UpdateGridState(voltageV, frequencyHz, true);
                pv.Update(simTime, elapsed);
            }
        }

        /// <summary>
        /// 计算并提交外部输入接通时的净交换。正为输入向保护母线送电，负为保护母线经 STS 反送。
        /// commit=false 只用于同一步先向 STS 选择器提供需求预测；最终以 commit=true 的结果为准。
        /// </summary>
        internal StsProtectedOutputSnapshot CommitGridConnected(
            StsSourceId source, double voltageV, double frequencyHz, TimeSpan elapsed, bool commit = true)
        {
            string mode = source == StsSourceId.A ? "AConnected"
                : source == StsSourceId.B ? "BConnected" : "DeEnergized";
            if (source == StsSourceId.None || voltageV <= 1 || frequencyHz <= 1)
            {
                var off = BuildSnapshot(
                    mode, false, false, 0, 0,
                    pvAvailable: 0, pvUsed: 0, pvQ: 0, charge: 0, discharge: 0,
                    netP: 0, netQ: 0, servedP: 0, servedQ: 0,
                    unservedP: SumLoadActive(), unservedQ: SumLoadReactive());
                if (commit) LastSnapshot = off;
                return off;
            }

            double loadP = SumLoadActive();
            double loadQ = SumLoadReactive();
            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            double pvQ = _pvDevices.Sum(p => p.HvReactivePowerKvar);
            double pvUsed = pvAvailable;
            double balance = loadP - pvUsed; // 正=缺额，负=PV 富余
            double charge = 0;
            double discharge = 0;
            if (_config.AutoBalanceStorageInGridMode)
                balance = AllocateStorage(ref balance, elapsed, commit, out charge, out discharge);

            double netP = balance;
            double curtailed = 0;
            if (!_config.AllowReversePower && netP < 0)
            {
                curtailed = -netP;
                pvUsed = Math.Max(0, pvUsed - curtailed);
                netP = 0;
            }
            double netQ = loadQ - pvQ;
            double servedP = Math.Max(0, loadP - Math.Max(0, netP - charge));
            if (netP >= 0) servedP = loadP; // 输入或本步储能已完全承担本地净缺额
            double servedQ = loadQ;
            var result = BuildSnapshot(
                mode, true, false, voltageV, frequencyHz,
                pvAvailable, pvUsed, pvQ, charge, discharge,
                netP, netQ, servedP, servedQ, 0, 0, curtailed);
            if (commit) LastSnapshot = result;
            return result;
        }

        /// <summary>输出侧构网运行：本地储能建立额定 V/f，独立平衡 PV、负载和储能 SOC。</summary>
        internal StsProtectedOutputSnapshot CommitIsland(TimeSpan elapsed, bool allowGridForming = true)
        {
            double loadP = SumLoadActive();
            double loadQ = SumLoadReactive();
            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            double pvQ = _pvDevices.Sum(p => p.HvReactivePowerKvar);
            bool canForm = allowGridForming && HasGridFormingStorage;
            if (!canForm)
            {
                var off = BuildSnapshot("DeEnergized", false, false, 0, 0,
                    pvAvailable, 0, 0, 0, 0, 0, 0, 0, 0, loadP, loadQ, pvAvailable);
                LastSnapshot = off;
                return off;
            }

            double balance = loadP - pvAvailable;
            double charge = 0;
            double discharge = 0;
            double pvUsed = pvAvailable;
            double curtailed = 0;
            double servedP, unservedP;
            double servedQ = loadQ;
            double unservedQ = 0;
            if (balance > 0)
            {
                // 本地不足：可充放储能共同承担缺额，仍不足部分才是未供电负载。
                balance = AllocateStorage(ref balance, elapsed, commit: true, out charge, out discharge);
                servedP = loadP - Math.Max(0, balance);
                unservedP = Math.Max(0, balance);
                if (unservedP > 0)
                {
                    servedQ = loadP > 1e-9 ? loadQ * (servedP / loadP) : 0;
                    unservedQ = loadQ - servedQ;
                }
            }
            else
            {
                // 本地 PV 富余：先向储能用剩余容量充电，仍富余则限发。
                balance = AllocateStorage(ref balance, elapsed, commit: true, out charge, out discharge);
                servedP = loadP;
                unservedP = 0;
                double expectedUsed = loadP + charge;
                pvUsed = Math.Min(pvAvailable, Math.Max(0, expectedUsed));
                curtailed = Math.Max(0, pvAvailable - pvUsed);
            }
            var result = BuildSnapshot(
                "LocalGridForming", true, true,
                _profile.NominalLineVoltageV, _profile.NominalFrequencyHz,
                pvAvailable, pvUsed, pvUsed > 0 ? pvQ * (pvUsed / Math.Max(1e-9, pvAvailable)) : 0,
                charge, discharge, 0, 0,
                servedP, servedQ, unservedP, unservedQ, curtailed);
            LastSnapshot = result;
            return result;
        }

        internal StsProtectedOutputSnapshot CommitDeEnergized()
        {
            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            var result = BuildSnapshot("DeEnergized", false, false, 0, 0,
                pvAvailable, 0, 0, 0, 0, 0, 0, 0, 0, SumLoadActive(), SumLoadReactive(), pvAvailable);
            LastSnapshot = result;
            return result;
        }

        private double AllocateStorage(
            ref double balance, TimeSpan elapsed, bool commit, out double chargeTotal, out double dischargeTotal)
        {
            chargeTotal = 0;
            dischargeTotal = 0;
            double hours = Math.Max(0, elapsed.TotalHours);
            if (balance < -1e-9)
            {
                double remaining = -balance;
                foreach (var storage in _storages)
                {
                    double limit = storage.MaxChargeAcKw(hours);
                    double take = Math.Min(Math.Max(0, limit), remaining);
                    if (take <= 1e-9) continue;
                    if (commit) storage.ApplyCharge(take, hours);
                    chargeTotal += take;
                    remaining -= take;
                    if (remaining <= 1e-9) break;
                }
                balance += chargeTotal;
            }
            else if (balance > 1e-9)
            {
                double remaining = balance;
                foreach (var storage in _storages)
                {
                    double limit = storage.MaxDischargeAcKw(hours);
                    double take = Math.Min(Math.Max(0, limit), remaining);
                    if (take <= 1e-9) continue;
                    if (commit) storage.ApplyDischarge(take, hours);
                    dischargeTotal += take;
                    remaining -= take;
                    if (remaining <= 1e-9) break;
                }
                balance -= dischargeTotal;
            }
            return balance;
        }

        private StsProtectedOutputSnapshot BuildSnapshot(
            string mode, bool energized, bool localGf,
            double voltage, double frequency,
            double pvAvailable, double pvUsed, double pvQ, double charge, double discharge,
            double netP, double netQ, double servedP, double servedQ,
            double unservedP, double unservedQ, double curtailed = double.NaN)
        {
            var storageSnaps = _storages.Select(s => s.BuildSnapshot(energized && localGf)).ToList();
            double rated = _storages.Sum(s => s.Config.RatedEnergyKwh);
            double totalEnergy = _storages.Sum(s => s.EnergyKwh);
            return new StsProtectedOutputSnapshot
            {
                BusId = _config.BusId,
                Name = _config.Name,
                OutputBusEnergized = energized,
                LocalGridFormingActive = localGf,
                SupplyMode = mode,
                LineVoltageV = voltage,
                FrequencyHz = frequency,
                LoadActivePowerKw = SumLoadActive(),
                LoadReactivePowerKvar = SumLoadReactive(),
                ServedLoadActivePowerKw = servedP,
                ServedLoadReactivePowerKvar = servedQ,
                UnservedLoadActivePowerKw = unservedP,
                UnservedLoadReactivePowerKvar = unservedQ,
                PvAvailableActivePowerKw = pvAvailable,
                PvUsedActivePowerKw = pvUsed,
                PvCurtailedActivePowerKw = double.IsNaN(curtailed) ? Math.Max(0, pvAvailable - pvUsed) : curtailed,
                PvReactivePowerKvar = pvQ,
                StorageChargePowerKw = charge,
                StorageDischargePowerKw = discharge,
                NetExchangeActivePowerKw = netP,
                NetExchangeReactivePowerKvar = netQ,
                TotalStorageEnergyKwh = totalEnergy,
                TotalStorageRatedEnergyKwh = rated,
                WeightedSoc = rated > 1e-9 ? totalEnergy / rated : 0,
                Storages = storageSnaps
            };
        }

        private double SumLoadActive() => _config.Loads.Sum(l => Math.Max(0, l.ActivePowerKw));
        private double SumLoadReactive() => _config.Loads.Sum(l => l.ReactivePowerKvar);

        private sealed class StorageState
        {
            private double _soc;

            public StorageState(StsOutputStorageConfig config)
            {
                Config = config ?? throw new ArgumentNullException(nameof(config));
                if (!double.IsFinite(config.RatedEnergyKwh) || config.RatedEnergyKwh <= 0)
                    throw new ArgumentOutOfRangeException(nameof(config.RatedEnergyKwh), $"储能 {config.Id} 额定能量必须为正有限值");
                if (!double.IsFinite(config.RatedPowerKw) || config.RatedPowerKw <= 0
                    || !double.IsFinite(config.MaxPowerKw) || config.MaxPowerKw <= 0)
                    throw new ArgumentOutOfRangeException(nameof(config.MaxPowerKw), $"储能 {config.Id} 额定/最大功率必须为正有限值");
                if (!double.IsFinite(config.MinSoc) || !double.IsFinite(config.MaxSoc)
                    || config.MinSoc < 0 || config.MaxSoc > 1 || config.MinSoc >= config.MaxSoc)
                    throw new ArgumentOutOfRangeException(nameof(config.MinSoc), $"储能 {config.Id} SOC 上下限无效");
                if (!double.IsFinite(config.InitialSoc))
                    throw new ArgumentOutOfRangeException(nameof(config.InitialSoc), $"储能 {config.Id} 初始 SOC 必须为有限值");
                if (!double.IsFinite(config.Efficiency) || config.Efficiency <= 0 || config.Efficiency > 1)
                    throw new ArgumentOutOfRangeException(nameof(config.Efficiency), $"储能 {config.Id} 效率须在 (0,1]");
                if (!double.IsFinite(config.MaxChargeRate) || config.MaxChargeRate <= 0)
                    throw new ArgumentOutOfRangeException(nameof(config.MaxChargeRate), $"储能 {config.Id} 最大充电倍率必须为正");
                _soc = Math.Clamp(config.InitialSoc, config.MinSoc, config.MaxSoc);
            }

            public StsOutputStorageConfig Config { get; }
            public double EnergyKwh => Config.RatedEnergyKwh * _soc;

            public bool CanEstablishVoltage() =>
                Config.GridFormingEnabled
                && _soc > Config.MinSoc + 1e-9
                && MaxDischargeAcKw(0) > 1e-9;

            public double MaxChargeAcKw(double hours)
            {
                double power = Math.Min(
                    Math.Min(Config.MaxChargePowerKw, Config.MaxPowerKw),
                    Config.RatedEnergyKwh * Config.MaxChargeRate);
                power = Math.Max(0, power);
                double roomKwh = Math.Max(0, (Config.MaxSoc - _soc) * Config.RatedEnergyKwh);
                if (hours > 1e-12)
                    power = Math.Min(power, roomKwh / (Config.Efficiency * hours));
                else if (roomKwh <= 1e-12)
                    power = 0;
                return Math.Max(0, power);
            }

            public double MaxDischargeAcKw(double hours)
            {
                double power = Math.Min(
                    Math.Min(Config.MaxDischargePowerKw, Config.MaxPowerKw),
                    Config.RatedEnergyKwh * Config.MaxChargeRate);
                power = Math.Max(0, power);
                double availableKwh = Math.Max(0, (_soc - Config.MinSoc) * Config.RatedEnergyKwh);
                if (hours > 1e-12)
                    power = Math.Min(power, availableKwh * Config.Efficiency / hours);
                else if (availableKwh <= 1e-12)
                    power = 0;
                return Math.Max(0, power);
            }

            public void ApplyCharge(double acKw, double hours)
            {
                if (hours <= 0 || acKw <= 0) return;
                _soc = Math.Clamp(
                    _soc + acKw * Config.Efficiency * hours / Config.RatedEnergyKwh,
                    Config.MinSoc, Config.MaxSoc);
            }

            public void ApplyDischarge(double acKw, double hours)
            {
                if (hours <= 0 || acKw <= 0) return;
                _soc = Math.Clamp(
                    _soc - acKw * hours / (Config.Efficiency * Config.RatedEnergyKwh),
                    Config.MinSoc, Config.MaxSoc);
            }

            public StsOutputStorageSnapshot BuildSnapshot(bool islandGridForming) => new()
            {
                Id = Config.Id,
                Name = Config.Name,
                Soc = _soc,
                EnergyKwh = EnergyKwh,
                GridFormingActive = islandGridForming && Config.GridFormingEnabled,
                GridFormingEnabled = Config.GridFormingEnabled
            };
        }
    }
}
