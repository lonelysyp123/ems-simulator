using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    /// <summary>
    /// 挂接在径向网络上的一个独立 STS 受保护负载支路。A/B 必须是同一电压等级的
    /// 两个现有求解母线；支路只把稳态 P/Q 加到当前选中的母线，不改变网络拓扑或产生反馈路径。
    /// </summary>
    public sealed class StsProtectedLoadBranch
    {
        private readonly StsSubsystem _subsystem;
        private readonly double _loadActivePowerKw;
        private readonly double _loadReactivePowerKvar;
        private readonly StsProtectedOutputNetwork? _outputNetwork;
        private readonly ElectricalBusNode _sourceA;
        private readonly ElectricalBusNode _sourceB;

        internal StsProtectedLoadBranch(
            string branchId,
            StsDevice device,
            ElectricalBusNode sourceA,
            ElectricalBusNode sourceB,
            Func<bool> sourceAAcceptsLoad,
            Func<bool> sourceBAcceptsLoad,
            double loadActivePowerKw,
            double loadReactivePowerKvar,
            StsProtectedOutputNetworkConfig? outputNetworkConfig = null,
            StsProtectedOutputNetwork? outputNetwork = null)
        {
            if (string.IsNullOrWhiteSpace(branchId))
                throw new ArgumentException("支路 Id 不能为空", nameof(branchId));
            if (sourceA == null || sourceB == null)
                throw new ArgumentNullException(sourceA == null ? nameof(sourceA) : nameof(sourceB));
            if (device == null)
                throw new ArgumentNullException(nameof(device));
            if (ReferenceEquals(sourceA, sourceB))
                throw new ArgumentException("STS 的 A/B 输入不能接在同一条母线上", nameof(sourceB));
            if (!double.IsFinite(loadActivePowerKw) || loadActivePowerKw < 0)
                throw new ArgumentOutOfRangeException(nameof(loadActivePowerKw), "受保护负载有功需求必须是非负有限值");
            if (!double.IsFinite(loadReactivePowerKvar))
                throw new ArgumentOutOfRangeException(nameof(loadReactivePowerKvar), "受保护负载无功需求必须为有限值");
            if (Math.Abs(device.Profile.NominalLineVoltageV - sourceA.NominalLineVoltageV) > 1.0
                || Math.Abs(device.Profile.NominalLineVoltageV - sourceB.NominalLineVoltageV) > 1.0)
                throw new ArgumentException("STS 电压档案必须与 A/B 输入母线的标称电压一致", nameof(device));

            BranchId = branchId;
            SourceABusId = sourceA.BusId;
            SourceBBusId = sourceB.BusId;
            _sourceA = sourceA;
            _sourceB = sourceB;
            _outputNetwork = outputNetwork;
            if (outputNetworkConfig != null || _outputNetwork != null)
            {
                loadActivePowerKw = outputNetworkConfig?.AllLoads().Sum(l => l.ActivePowerKw) ?? 0;
                loadReactivePowerKvar = outputNetworkConfig?.AllLoads().Sum(l => l.ReactivePowerKvar) ?? 0;
            }
            _loadActivePowerKw = loadActivePowerKw;
            _loadReactivePowerKvar = loadReactivePowerKvar;
            if (outputNetworkConfig != null && _outputNetwork == null)
            {
                _outputNetwork = new StsProtectedOutputNetwork(outputNetworkConfig, device.Profile);
            }

            var zoneA = new StsBusSupplyZone("sourceA", sourceA, sourceAAcceptsLoad);
            var zoneB = new StsBusSupplyZone("sourceB", sourceB, sourceBAcceptsLoad);
            _subsystem = new StsSubsystem(zoneA, zoneB, device);
            sourceA.RegisterContributor(new StsBusPowerContributor($"{branchId}:sourceA", zoneA));
            sourceB.RegisterContributor(new StsBusPowerContributor($"{branchId}:sourceB", zoneB));
        }

        public string BranchId { get; }
        public string SourceABusId { get; }
        public string SourceBBusId { get; }
        public StsDevice Device => _subsystem.Device;
        public double ProtectedLoadActivePowerKw => _loadActivePowerKw;
        public double ProtectedLoadReactivePowerKvar => _loadReactivePowerKvar;
        public StsSubsystem Subsystem => _subsystem;
        public StsProtectedOutputNetwork? OutputNetwork => _outputNetwork;
        public StsProtectedOutputSnapshot? ProtectedOutputSnapshot => _outputNetwork?.LastSnapshot;
        public StsProtectedOutputSnapshot? PredictGridExchangeForCapacity() => _outputNetwork?.PredictGridExchange();
        public StsSubsystemSnapshot GetSnapshot()
        {
            var snapshot = _subsystem.GetSnapshot();
            var network = _outputNetwork?.LastSnapshot;
            if (network == null)
                return snapshot;

            bool localSupply = network.LocalGridFormingActive
                && snapshot.Device.ActiveSource == StsSourceId.None;
            var allocation = localSupply
                ? new StsPowerAllocation
                {
                    Output = new StsPowerDraw(
                        network.ServedLoadActivePowerKw + network.StorageChargePowerKw,
                        network.ServedLoadReactivePowerKvar),
                    UnservedActivePowerKw = network.UnservedLoadActivePowerKw,
                    UnservedReactivePowerKvar = network.UnservedLoadReactivePowerKvar
                }
                : snapshot.Allocation;
            return new StsSubsystemSnapshot
            {
                SourceAZoneId = snapshot.SourceAZoneId,
                SourceBZoneId = snapshot.SourceBZoneId,
                Device = snapshot.Device,
                Allocation = allocation,
                ProtectedOutput = network
            };
        }

        internal void Step(DateTime simulationTime, TimeSpan elapsed)
        {
            if (_outputNetwork != null)
            {
                StepWithProtectedOutputNetwork(simulationTime, elapsed, _outputNetwork);
                return;
            }
            _subsystem.Step(
                simulationTime,
                elapsed,
                _loadActivePowerKw,
                _loadReactivePowerKvar);
        }

        private void StepWithProtectedOutputNetwork(
            DateTime simulationTime, TimeSpan elapsed, StsProtectedOutputNetwork network)
        {
            var before = _subsystem.Device.GetSnapshot();
            bool localMode = before.ActiveSource == StsSourceId.None
                && network.LastSnapshot.LocalGridFormingActive;
            TimeSpan dt = elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
            bool aRawEligible = IsRawInputEligible(_sourceA, _subsystem.Device.Profile);
            bool bRawEligible = IsRawInputEligible(_sourceB, _subsystem.Device.Profile);

            if (localMode)
            {
                // 输出侧构网时先由本地储能承担负载，防止外部输入未经确认就并联。
                bool allowClosure = network.Config.AutoReconnectWhenInputRestored
                    && (aRawEligible || bRawEligible);
                network.PreparePhotovoltaics(
                    simulationTime, elapsed, true,
                    _subsystem.Device.Profile.NominalLineVoltageV,
                    _subsystem.Device.Profile.NominalFrequencyHz);
                network.CommitIsland(dt, allowGridForming: true);
                var sub = _subsystem.Step(
                    simulationTime, elapsed, 0, 0, blockExternalClosure: !allowClosure);
                // 若本步完成回并，本步仍由本地构网支撑，下一步按所选输入跟网。
                return;
            }

            if (before.ActiveSource != StsSourceId.None)
            {
                var bus = before.ActiveSource == StsSourceId.A ? _sourceA : _sourceB;
                bool busOk = bus.LineVoltageV > 1 && bus.FrequencyHz > 1;
                double voltage = busOk ? bus.LineVoltageV : _subsystem.Device.Profile.NominalLineVoltageV;
                double frequency = busOk ? bus.FrequencyHz : _subsystem.Device.Profile.NominalFrequencyHz;
                network.PreparePhotovoltaics(simulationTime, elapsed, true, voltage, frequency);
                var plan = network.CommitGridConnected(before.ActiveSource, voltage, frequency, dt, commit: false);
                var sub = _subsystem.Step(
                    simulationTime, elapsed,
                    plan.NetExchangeActivePowerKw,
                    plan.NetExchangeReactivePowerKvar);
                if (sub.Device.ActiveSource != StsSourceId.None)
                {
                    var actualBus = sub.Device.ActiveSource == StsSourceId.A ? _sourceA : _sourceB;
                    bool actualOk = actualBus.LineVoltageV > 1 && actualBus.FrequencyHz > 1;
                    network.CommitGridConnected(
                        sub.Device.ActiveSource,
                        actualOk ? actualBus.LineVoltageV : voltage,
                        actualOk ? actualBus.FrequencyHz : frequency,
                        dt, commit: true);
                }
                else
                {
                    network.CommitIsland(dt, allowGridForming: true);
                }
                return;
            }

            // 当前没有接通外部输入：先尝试正常选择/投切；仍无可选输入时启动本地构网储能。
            var profile = _subsystem.Device.Profile;
            network.PreparePhotovoltaics(
                simulationTime, elapsed, true, profile.NominalLineVoltageV, profile.NominalFrequencyHz);
            var prospective = network.CommitGridConnected(
                StsSourceId.A, profile.NominalLineVoltageV, profile.NominalFrequencyHz, dt, commit: false);
            var result = _subsystem.Step(
                simulationTime, elapsed,
                prospective.NetExchangeActivePowerKw,
                prospective.NetExchangeReactivePowerKvar);
            if (result.Device.ActiveSource != StsSourceId.None)
            {
                var activeBus = result.Device.ActiveSource == StsSourceId.A ? _sourceA : _sourceB;
                bool busOk = activeBus.LineVoltageV > 1 && activeBus.FrequencyHz > 1;
                network.CommitGridConnected(
                    result.Device.ActiveSource,
                    busOk ? activeBus.LineVoltageV : profile.NominalLineVoltageV,
                    busOk ? activeBus.FrequencyHz : profile.NominalFrequencyHz,
                    dt, commit: true);
            }
            else
            {
                network.CommitIsland(dt, allowGridForming: true);
            }
        }

        private static bool IsRawInputEligible(ElectricalBusNode bus, StsVoltageProfile profile)
        {
            double v = bus.LineVoltageV;
            double f = bus.FrequencyHz;
            return v >= profile.QualifyVoltageMinV && v <= profile.QualifyVoltageMaxV
                && f >= profile.QualifyFrequencyMinHz && f <= profile.QualifyFrequencyMaxHz;
        }

        private sealed class StsBusSupplyZone : IStsSupplyZone
        {
            private readonly ElectricalBusNode _bus;
            private readonly Func<bool> _canAcceptLoad;
            private StsPowerDraw _draw;

            public StsBusSupplyZone(string zoneId, ElectricalBusNode bus, Func<bool> canAcceptLoad)
            {
                ZoneId = zoneId;
                _bus = bus;
                _canAcceptLoad = canAcceptLoad ?? throw new ArgumentNullException(nameof(canAcceptLoad));
            }

            public string ZoneId { get; }

            public StsSourceReading Read(DateTime simulationTime, TimeSpan elapsed) =>
                new(
                    IsEnergized: _bus.LineVoltageV > 1.0,
                    LineVoltageV: _bus.LineVoltageV,
                    FrequencyHz: _bus.FrequencyHz,
                    CanAcceptLoad: _canAcceptLoad());

            public void ApplyPowerDraw(StsPowerDraw draw) => _draw = draw;

            public StsPowerDraw Draw => _draw;
        }

        private sealed class StsBusPowerContributor : IBusPowerContributor
        {
            private readonly StsBusSupplyZone _zone;

            public StsBusPowerContributor(string contributorId, StsBusSupplyZone zone)
            {
                ContributorId = contributorId;
                _zone = zone;
            }

            public string ContributorId { get; }

            public BusPowerContribution GetBusPowerContribution(DeviceStepContext context)
            {
                var draw = _zone.Draw;
                // 网络侧沿用 LoadDevice 符号：负有功=负荷消耗；无功维持调用方给定方向。
                return new BusPowerContribution(-draw.ActivePowerKw, draw.ReactivePowerKvar);
            }
        }
    }
}
