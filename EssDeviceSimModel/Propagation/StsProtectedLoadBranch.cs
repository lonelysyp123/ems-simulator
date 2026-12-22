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

        internal StsProtectedLoadBranch(
            string branchId,
            StsDevice device,
            ElectricalBusNode sourceA,
            ElectricalBusNode sourceB,
            Func<bool> sourceAAcceptsLoad,
            Func<bool> sourceBAcceptsLoad,
            double loadActivePowerKw,
            double loadReactivePowerKvar)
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
            _loadActivePowerKw = loadActivePowerKw;
            _loadReactivePowerKvar = loadReactivePowerKvar;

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
        public StsSubsystemSnapshot GetSnapshot() => _subsystem.GetSnapshot();

        internal void Step(DateTime simulationTime, TimeSpan elapsed)
        {
            _subsystem.Step(
                simulationTime,
                elapsed,
                _loadActivePowerKw,
                _loadReactivePowerKvar);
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
