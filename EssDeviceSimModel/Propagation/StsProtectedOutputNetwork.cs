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

    public sealed class StsOutputTransformerSnapshot
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string ParentTransformerId { get; init; } = "";
        public string PrimaryBusId { get; init; } = "";
        public string SecondaryBusId { get; init; } = "";
        public string SecondaryBusName { get; init; } = "";
        public double PrimaryVoltageV { get; init; }
        public double SecondaryVoltageV { get; init; }
        public bool SecondaryBusEnergized { get; init; }
        public double SecondaryLineVoltageV { get; init; }
        public double SecondaryActivePowerKw { get; init; }
        public double SecondaryReactivePowerKvar { get; init; }
        public double LossActivePowerKw { get; init; }
        public double LossReactivePowerKvar { get; init; }
        public double PrimaryActivePowerKw { get; init; }
        public double PrimaryReactivePowerKvar { get; init; }
        public double LoadingPercent { get; init; }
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
        public double TransformerLossActivePowerKw { get; init; }
        public double TransformerLossReactivePowerKvar { get; init; }
        /// <summary>受保护网络与 STS 输入侧的有功交换需求：正=从所选输入吸收，负=经 STS 反送。</summary>
        public double NetExchangeActivePowerKw { get; init; }
        public double NetExchangeReactivePowerKvar { get; init; }
        public double TotalStorageEnergyKwh { get; init; }
        public double TotalStorageRatedEnergyKwh { get; init; }
        public double WeightedSoc { get; init; }
        public IReadOnlyList<StsOutputStorageSnapshot> Storages { get; init; } = Array.Empty<StsOutputStorageSnapshot>();
        public IReadOnlyList<StsOutputTransformerSnapshot> Transformers { get; init; } = Array.Empty<StsOutputTransformerSnapshot>();
    }

    /// <summary>
    /// STS 输出侧的小型受保护交流网络。稳态计算中：
    /// - 与外部输入接通时按所选母线电压/频率运行，PV 与负载及储能净差额经 STS 交换；
    /// - 外部输入均不可用时，由具备构网许可且有可用 SOC 的储能建立额定电压/频率，
    ///   PV 先供负载，富余给储能充电或限发，不足由储能放电，再不足按负载未供电处理。
    /// 储能能量按 SOC 窗口和充放电效率积分，不使用固定负载标量替代。
    /// 网络中的通用变压器支路按变比和铭牌铁损/铜损/短路阻抗计入同一功率平衡。
    /// </summary>
    public sealed class StsProtectedOutputNetwork
    {
        private readonly StsProtectedOutputNetworkConfig _config;
        private readonly StsVoltageProfile _profile;
        private readonly List<PvUnitDevice> _pvDevices;
        private readonly List<StsOutputLoadConfig> _loads;
        private readonly List<StorageState> _storages;
        private readonly List<BranchRuntime> _transformerBranches;
        private readonly BranchRuntime _rootBranch;

        internal StsProtectedOutputNetwork(
            StsProtectedOutputNetworkConfig config,
            StsVoltageProfile profile)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            if (!double.IsFinite(profile.NominalLineVoltageV) || profile.NominalLineVoltageV <= 1)
                throw new ArgumentException("STS 电压档案无效", nameof(profile));
            if (config.Loads == null || config.PvUnits == null || config.Storages == null
                || config.Transformers == null)
                throw new ArgumentException("受保护输出网络资产列表不能为空", nameof(config));

            _pvDevices = new List<PvUnitDevice>();
            _loads = new List<StsOutputLoadConfig>();
            _storages = new List<StorageState>();
            _transformerBranches = new List<BranchRuntime>();
            _rootBranch = new BranchRuntime(null, "");

            int pvIndex = 0;
            AddBranchAssets(_rootBranch, config.Loads, config.PvUnits, config.Storages, ref pvIndex);
            foreach (var transformer in config.Transformers)
                AddTransformer(transformer, _rootBranch, ref pvIndex);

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
            UpdatePhotovoltaics(_rootBranch.PvDevices, simTime, elapsed, voltageV, frequencyHz);
            foreach (var branch in _transformerBranches)
            {
                UpdatePhotovoltaics(
                    branch.PvDevices, simTime, elapsed,
                    branch.Config!.SecondaryVoltageV, frequencyHz);
            }
        }

        private static void UpdatePhotovoltaics(
            IEnumerable<PvUnitDevice> devices,
            DateTime simTime,
            TimeSpan elapsed,
            double voltageV,
            double frequencyHz)
        {
            foreach (var pv in devices)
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
            ClearStorageAllocations();
            string mode = source == StsSourceId.A ? "AConnected"
                : source == StsSourceId.B ? "BConnected" : "DeEnergized";
            if (source == StsSourceId.None || voltageV <= 1 || frequencyHz <= 1)
            {
                ComputeBranchFlows(energized: false, pvUsedTotal: 0, out _, out _);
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
            double pvQAvailable = _pvDevices.Sum(p => p.HvReactivePowerKvar);
            double pvUsed = pvAvailable;
            double lossP = 0;
            double lossQ = 0;

            // 变压器损耗取决于支路实际潮流，先做不动点预览；不改 SOC。
            for (int iteration = 0; iteration < 8; iteration++)
            {
                double previewBalance = loadP + lossP - pvAvailable;
                double previewCharge = 0;
                double previewDischarge = 0;
                if (_config.AutoBalanceStorageInGridMode)
                {
                    previewBalance = AllocateStorage(
                        ref previewBalance, elapsed, commit: false,
                        out previewCharge, out previewDischarge);
                }
                double candidatePvUsed = pvAvailable;
                if (!_config.AllowReversePower && previewBalance < 0)
                    candidatePvUsed = Math.Max(0, pvAvailable + previewBalance);

                ComputeBranchFlows(true, candidatePvUsed, out double nextLossP, out double nextLossQ);
                bool converged = Math.Abs(nextLossP - lossP) <= 1e-6
                    && Math.Abs(nextLossQ - lossQ) <= 1e-6
                    && Math.Abs(candidatePvUsed - pvUsed) <= 1e-6;
                lossP = nextLossP;
                lossQ = nextLossQ;
                pvUsed = candidatePvUsed;
                if (converged) break;
            }

            double balance = loadP + lossP - pvAvailable;
            double charge = 0;
            double discharge = 0;
            if (_config.AutoBalanceStorageInGridMode)
            {
                balance = AllocateStorage(
                    ref balance, elapsed, commit,
                    out charge, out discharge);
            }
            if (!_config.AllowReversePower && balance < 0)
            {
                pvUsed = Math.Max(0, pvAvailable + balance);
                balance = 0;
            }
            else
            {
                pvUsed = pvAvailable;
            }
            ComputeBranchFlows(true, pvUsed, out lossP, out lossQ);
            double curtailed = Math.Max(0, pvAvailable - pvUsed);
            double pvQUsed = pvAvailable > 1e-9
                ? pvQAvailable * Math.Clamp(pvUsed / pvAvailable, 0, 1)
                : 0;
            double netP = balance;
            double netQ = loadQ + lossQ - pvQUsed;
            double servedP = Math.Max(0, loadP - Math.Max(0, netP - charge));
            if (netP >= 0) servedP = loadP; // 输入或本步储能已完全承担本地净缺额
            double servedQ = loadQ;
            var result = BuildSnapshot(
                mode, true, false, voltageV, frequencyHz,
                pvAvailable, pvUsed, pvQUsed, charge, discharge,
                netP, netQ, servedP, servedQ, 0, 0, curtailed);
            if (commit) LastSnapshot = result;
            return result;
        }

        /// <summary>输出侧构网运行：本地储能建立额定 V/f，独立平衡 PV、负载和储能 SOC。</summary>
        internal StsProtectedOutputSnapshot CommitIsland(TimeSpan elapsed, bool allowGridForming = true)
        {
            ClearStorageAllocations();
            double loadP = SumLoadActive();
            double loadQ = SumLoadReactive();
            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            double pvQAvailable = _pvDevices.Sum(p => p.HvReactivePowerKvar);
            bool canForm = allowGridForming && HasGridFormingStorage;
            if (!canForm)
            {
                ComputeBranchFlows(false, 0, out _, out _);
                var off = BuildSnapshot("DeEnergized", false, false, 0, 0,
                    pvAvailable, 0, 0, 0, 0, 0, 0, 0, 0, loadP, loadQ, pvAvailable);
                LastSnapshot = off;
                return off;
            }

            double lossP = 0;
            double lossQ = 0;
            double usedPv = pvAvailable;
            for (int iteration = 0; iteration < 8; iteration++)
            {
                // 统一按“全部 PV 可用时的净差额”分配储能；流程收敛后再确定实际消纳 PV。
                double balance = loadP + lossP - pvAvailable;
                double charge = 0;
                double discharge = 0;
                AllocateStorage(ref balance, elapsed, commit: false, out charge, out discharge);
                double candidatePvUsed = balance > 1e-9
                    ? pvAvailable
                    : Math.Min(pvAvailable, Math.Max(0, loadP + lossP + charge));
                ComputeBranchFlows(true, candidatePvUsed, out double nextLossP, out double nextLossQ);
                bool converged = Math.Abs(nextLossP - lossP) <= 1e-6
                    && Math.Abs(nextLossQ - lossQ) <= 1e-6
                    && Math.Abs(candidatePvUsed - usedPv) <= 1e-6;
                lossP = nextLossP;
                lossQ = nextLossQ;
                usedPv = candidatePvUsed;
                if (converged) break;
            }

            double finalBalance = loadP + lossP - pvAvailable;
            bool wasDeficit = finalBalance > 1e-9;
            double finalCharge = 0;
            double finalDischarge = 0;
            finalBalance = AllocateStorage(
                ref finalBalance, elapsed, commit: true,
                out finalCharge, out finalDischarge);
            double servedP;
            double unservedP;
            if (wasDeficit)
            {
                unservedP = Math.Max(0, Math.Min(loadP, finalBalance));
                servedP = loadP - unservedP;
                usedPv = pvAvailable;
            }
            else
            {
                servedP = loadP;
                unservedP = 0;
                usedPv = Math.Min(pvAvailable, Math.Max(0, loadP + lossP + finalCharge));
            }
            double servedQ = loadQ;
            double unservedQ = 0;
            if (unservedP > 0)
            {
                servedQ = loadP > 1e-9 ? loadQ * (servedP / loadP) : 0;
                unservedQ = loadQ - servedQ;
            }
            ComputeBranchFlows(true, usedPv, out lossP, out lossQ);
            double pvQUsed = pvAvailable > 1e-9
                ? pvQAvailable * Math.Clamp(usedPv / pvAvailable, 0, 1)
                : 0;
            double curtailed = Math.Max(0, pvAvailable - usedPv);
            var result = BuildSnapshot(
                "LocalGridForming", true, true,
                _profile.NominalLineVoltageV, _profile.NominalFrequencyHz,
                pvAvailable, usedPv, pvQUsed,
                finalCharge, finalDischarge, 0, 0,
                servedP, servedQ, unservedP, unservedQ, curtailed);
            LastSnapshot = result;
            return result;
        }

        internal StsProtectedOutputSnapshot CommitDeEnergized()
        {
            ClearStorageAllocations();
            ComputeBranchFlows(false, 0, out _, out _);
            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            var result = BuildSnapshot("DeEnergized", false, false, 0, 0,
                pvAvailable, 0, 0, 0, 0, 0, 0, 0, 0, SumLoadActive(), SumLoadReactive(), pvAvailable);
            LastSnapshot = result;
            return result;
        }

        private double AllocateStorage(
            ref double balance, TimeSpan elapsed, bool commit, out double chargeTotal, out double dischargeTotal)
        {
            foreach (var storage in _storages)
                storage.ClearAllocation();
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
                    storage.AllocatedChargeKw = take;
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
                    storage.AllocatedDischargeKw = take;
                    if (commit) storage.ApplyDischarge(take, hours);
                    dischargeTotal += take;
                    remaining -= take;
                    if (remaining <= 1e-9) break;
                }
                balance -= dischargeTotal;
            }
            return balance;
        }

        private void ClearStorageAllocations()
        {
            foreach (var storage in _storages)
                storage.ClearAllocation();
        }

        private void AddBranchAssets(
            BranchRuntime branch,
            IEnumerable<StsOutputLoadConfig> loads,
            IEnumerable<StsOutputPvConfig> pvs,
            IEnumerable<StsOutputStorageConfig> storages,
            ref int pvIndex)
        {
            foreach (var load in loads ?? Enumerable.Empty<StsOutputLoadConfig>())
            {
                if (load == null) throw new ArgumentException("受保护输出网络存在空负载配置", nameof(loads));
                _loads.Add(load);
                branch.Loads.Add(load);
            }
            foreach (var pv in pvs ?? Enumerable.Empty<StsOutputPvConfig>())
            {
                if (pv == null || string.IsNullOrWhiteSpace(pv.Id))
                    throw new ArgumentException("受保护输出网络存在缺少 Id 的光伏资产", nameof(pvs));
                pvIndex++;
                var device = PvUnitDevice.FromRuntime($"sts_pv_{pv.Id}_{pvIndex}", pv.Unit);
                _pvDevices.Add(device);
                branch.PvDevices.Add(device);
            }
            foreach (var storage in storages ?? Enumerable.Empty<StsOutputStorageConfig>())
            {
                if (storage == null || string.IsNullOrWhiteSpace(storage.Id))
                    throw new ArgumentException("受保护输出网络存在缺少 Id 的储能资产", nameof(storages));
                var state = new StorageState(storage);
                _storages.Add(state);
                branch.Storages.Add(state);
            }
        }

        private void AddTransformer(
            StsOutputTransformerConfig? transformer, BranchRuntime parent, ref int pvIndex)
        {
            if (transformer == null || string.IsNullOrWhiteSpace(transformer.Id))
                throw new ArgumentException("受保护输出网络存在缺少 Id 的变压器支路", nameof(transformer));
            if (!double.IsFinite(transformer.PrimaryVoltageV) || transformer.PrimaryVoltageV <= 1
                || !double.IsFinite(transformer.SecondaryVoltageV) || transformer.SecondaryVoltageV <= 1
                || transformer.PrimaryVoltageV <= transformer.SecondaryVoltageV)
                throw new ArgumentException(
                    $"受保护变压器「{transformer.Name}」一次/二次电压无效", nameof(transformer));
            if (!double.IsFinite(transformer.RatedPowerKva) || transformer.RatedPowerKva <= 0)
                throw new ArgumentException(
                    $"受保护变压器「{transformer.Name}」额定容量必须为正有限值", nameof(transformer));
            if (!double.IsFinite(transformer.NoLoadLossKw) || transformer.NoLoadLossKw < 0
                || !double.IsFinite(transformer.LoadLossKw) || transformer.LoadLossKw < 0
                || !double.IsFinite(transformer.ImpedancePercent) || transformer.ImpedancePercent < 0)
                throw new ArgumentException(
                    $"受保护变压器「{transformer.Name}」损耗或短路阻抗参数无效", nameof(transformer));
            if (transformer.Loads == null || transformer.PvUnits == null
                || transformer.Storages == null || transformer.Transformers == null)
                throw new ArgumentException(
                    $"受保护变压器「{transformer.Name}」下游资产列表不能为空", nameof(transformer));

            var branch = new BranchRuntime(transformer, parent.Config?.Id ?? "");
            parent.Children.Add(branch);
            _transformerBranches.Add(branch);
            AddBranchAssets(branch, transformer.Loads, transformer.PvUnits, transformer.Storages, ref pvIndex);
            foreach (var child in transformer.Transformers)
                AddTransformer(child, branch, ref pvIndex);
        }

        /// <summary>
        /// 从叶子支路向上汇总二次侧潮流，再叠加铁损、铜损和短路阻抗无功损耗。
        /// 根层外部交换仍只需把总负载/光伏/储能和所有支路损耗合并即可。
        /// </summary>
        private void ComputeBranchFlows(bool energized, double pvUsedTotal, out double totalLossP, out double totalLossQ)
        {
            totalLossP = 0;
            totalLossQ = 0;
            if (!energized)
            {
                foreach (var branch in _transformerBranches)
                    branch.ResetFlow();
                return;
            }

            double pvAvailable = _pvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
            double pvUseFactor = pvAvailable > 1e-9
                ? Math.Clamp(pvUsedTotal / pvAvailable, 0, 1)
                : 0;
            for (int i = _transformerBranches.Count - 1; i >= 0; i--)
            {
                var branch = _transformerBranches[i];
                var config = branch.Config!;
                double loadP = branch.Loads.Sum(l => Math.Max(0, l.ActivePowerKw));
                double loadQ = branch.Loads.Sum(l => l.ReactivePowerKvar);
                double ownPvAvailable = branch.PvDevices.Sum(p => Math.Max(0, p.HvActivePowerKw));
                double ownPvReactive = branch.PvDevices.Sum(p => p.HvReactivePowerKvar) * pvUseFactor;
                double ownPvUsed = ownPvAvailable * pvUseFactor;
                double charge = branch.Storages.Sum(s => s.AllocatedChargeKw);
                double discharge = branch.Storages.Sum(s => s.AllocatedDischargeKw);
                double childP = branch.Children.Sum(c => c.PrimaryActivePowerKw);
                double childQ = branch.Children.Sum(c => c.PrimaryReactivePowerKvar);

                double secondaryP = loadP - ownPvUsed + charge - discharge + childP;
                double secondaryQ = loadQ - ownPvReactive + childQ;
                double apparentKva = Math.Sqrt(secondaryP * secondaryP + secondaryQ * secondaryQ);
                double loadRatio = apparentKva / config.RatedPowerKva;
                double lossP = config.NoLoadLossKw + config.LoadLossKw * loadRatio * loadRatio;
                double lossQ = config.ImpedancePercent / 100.0 * loadRatio * loadRatio * config.RatedPowerKva;

                branch.SecondaryActivePowerKw = secondaryP;
                branch.SecondaryReactivePowerKvar = secondaryQ;
                branch.LossActivePowerKw = lossP;
                branch.LossReactivePowerKvar = lossQ;
                branch.PrimaryActivePowerKw = secondaryP + lossP;
                branch.PrimaryReactivePowerKvar = secondaryQ + lossQ;
                branch.LoadingPercent = loadRatio * 100;
                totalLossP += lossP;
                totalLossQ += lossQ;
            }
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
            var transformerSnaps = _transformerBranches.Select(b => new StsOutputTransformerSnapshot
            {
                Id = b.Config!.Id,
                Name = b.Config.Name,
                ParentTransformerId = b.ParentId,
                PrimaryBusId = b.Config.PrimaryBusId,
                SecondaryBusId = b.Config.SecondaryBusId,
                SecondaryBusName = b.Config.SecondaryBusName,
                PrimaryVoltageV = b.Config.PrimaryVoltageV,
                SecondaryVoltageV = b.Config.SecondaryVoltageV,
                SecondaryBusEnergized = energized,
                SecondaryLineVoltageV = energized ? b.Config.SecondaryVoltageV : 0,
                SecondaryActivePowerKw = b.SecondaryActivePowerKw,
                SecondaryReactivePowerKvar = b.SecondaryReactivePowerKvar,
                LossActivePowerKw = b.LossActivePowerKw,
                LossReactivePowerKvar = b.LossReactivePowerKvar,
                PrimaryActivePowerKw = b.PrimaryActivePowerKw,
                PrimaryReactivePowerKvar = b.PrimaryReactivePowerKvar,
                LoadingPercent = b.LoadingPercent
            }).ToList();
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
                TransformerLossActivePowerKw = _transformerBranches.Sum(b => b.LossActivePowerKw),
                TransformerLossReactivePowerKvar = _transformerBranches.Sum(b => b.LossReactivePowerKvar),
                NetExchangeActivePowerKw = netP,
                NetExchangeReactivePowerKvar = netQ,
                TotalStorageEnergyKwh = totalEnergy,
                TotalStorageRatedEnergyKwh = rated,
                WeightedSoc = rated > 1e-9 ? totalEnergy / rated : 0,
                Storages = storageSnaps,
                Transformers = transformerSnaps
            };
        }

        private double SumLoadActive() => _loads.Sum(l => Math.Max(0, l.ActivePowerKw));
        private double SumLoadReactive() => _loads.Sum(l => l.ReactivePowerKvar);

        private sealed class BranchRuntime
        {
            public BranchRuntime(StsOutputTransformerConfig? config, string parentId)
            {
                Config = config;
                ParentId = parentId;
            }

            public StsOutputTransformerConfig? Config { get; }
            public string ParentId { get; }
            public List<StsOutputLoadConfig> Loads { get; } = new();
            public List<StorageState> Storages { get; } = new();
            public List<PvUnitDevice> PvDevices { get; } = new();
            public List<BranchRuntime> Children { get; } = new();
            public double SecondaryActivePowerKw { get; set; }
            public double SecondaryReactivePowerKvar { get; set; }
            public double LossActivePowerKw { get; set; }
            public double LossReactivePowerKvar { get; set; }
            public double PrimaryActivePowerKw { get; set; }
            public double PrimaryReactivePowerKvar { get; set; }
            public double LoadingPercent { get; set; }

            public void ResetFlow()
            {
                SecondaryActivePowerKw = 0;
                SecondaryReactivePowerKvar = 0;
                LossActivePowerKw = 0;
                LossReactivePowerKvar = 0;
                PrimaryActivePowerKw = 0;
                PrimaryReactivePowerKvar = 0;
                LoadingPercent = 0;
            }
        }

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
            public double AllocatedChargeKw { get; set; }
            public double AllocatedDischargeKw { get; set; }

            public void ClearAllocation()
            {
                AllocatedChargeKw = 0;
                AllocatedDischargeKw = 0;
            }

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
