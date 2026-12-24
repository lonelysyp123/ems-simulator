namespace EssSimulator.EssDeviceSimModel.Sts
{
    /// <summary>
    /// 上游交流供电分区向 STS 暴露的最小接口。A 区通常由市电提供，B 区由
    /// 柴发＋储能构网协调器提供；分区自己负责建压、同期、调频调压和容量核算。
    /// </summary>
    public interface IStsSupplyZone
    {
        string ZoneId { get; }

        /// <summary>读取本周期分区的实际电压、频率以及是否允许 STS 把下游负载接上来。</summary>
        StsSourceReading Read(DateTime simulationTime, TimeSpan elapsed);

        /// <summary>回写 STS 本周期实际取自该分区的稳态有功/无功需求；未选中时为零。</summary>
        void ApplyPowerDraw(StsPowerDraw draw);
    }

    public sealed class StsSubsystemSnapshot
    {
        public string SourceAZoneId { get; init; } = "";
        public string SourceBZoneId { get; init; } = "";
        public StsSnapshot Device { get; init; } = new();
        public StsPowerAllocation Allocation { get; init; } = new();
        /// <summary>非空表示该 STS 后面是真实受保护输出网络；包含 PV/储能/负载状态和母线电压频率。</summary>
        public EssSimulator.EssDeviceSimModel.Propagation.StsProtectedOutputSnapshot? ProtectedOutput { get; init; }
    }

    /// <summary>
    /// 一台 STS 与它所在的两个供电分区的运行协调器。它不计算上游电源的 U/f，
    /// 只提交分区读数、推进 STS，再把实际负载/损耗归属回写到被选中分区。
    /// 这样柴发＋储能的接入点是 <see cref="IStsSupplyZone"/>，不是修改选择状态机。
    /// </summary>
    public sealed class StsSubsystem
    {
        private readonly object _gate = new();
        private readonly IStsSupplyZone _zoneA;
        private readonly IStsSupplyZone _zoneB;
        private StsSubsystemSnapshot _last;

        public StsSubsystem(IStsSupplyZone sourceAZone, IStsSupplyZone sourceBZone, StsDevice device)
        {
            _zoneA = sourceAZone ?? throw new ArgumentNullException(nameof(sourceAZone));
            _zoneB = sourceBZone ?? throw new ArgumentNullException(nameof(sourceBZone));
            Device = device ?? throw new ArgumentNullException(nameof(device));

            if (string.IsNullOrWhiteSpace(_zoneA.ZoneId) || string.IsNullOrWhiteSpace(_zoneB.ZoneId))
                throw new ArgumentException("供电分区 ZoneId 不能为空");
            if (string.Equals(_zoneA.ZoneId, _zoneB.ZoneId, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A/B 必须是两个不同的供电分区", nameof(sourceBZone));

            var initial = Device.GetSnapshot();
            _last = new StsSubsystemSnapshot
            {
                SourceAZoneId = _zoneA.ZoneId,
                SourceBZoneId = _zoneB.ZoneId,
                Device = initial,
                Allocation = StsPowerFlowAllocator.Allocate(initial)
            };
        }

        public StsDevice Device { get; }
        public string SourceAZoneId => _zoneA.ZoneId;
        public string SourceBZoneId => _zoneB.ZoneId;

        /// <summary>
        /// 顺序固定为：读取两路分区 → 推进 STS 选择 → 计算归属 → 回写两路分区。
        /// 回写在选择之后，因此本步不会用新接上的负载去改写选择所依据的读数。
        /// </summary>
        public StsSubsystemSnapshot Step(
            DateTime simulationTime,
            TimeSpan elapsed,
            double loadActivePowerKw = 0,
            double loadReactivePowerKvar = 0,
            bool blockExternalClosure = false)
        {
            lock (_gate)
            {
                var readingA = _zoneA.Read(simulationTime, elapsed);
                var readingB = _zoneB.Read(simulationTime, elapsed);
                var device = Device.Step(
                    simulationTime,
                    elapsed,
                    readingA,
                    readingB,
                    loadActivePowerKw,
                    loadReactivePowerKvar,
                    blockExternalClosure);
                var allocation = StsPowerFlowAllocator.Allocate(device);

                _zoneA.ApplyPowerDraw(allocation.SourceA);
                _zoneB.ApplyPowerDraw(allocation.SourceB);
                _last = new StsSubsystemSnapshot
                {
                    SourceAZoneId = _zoneA.ZoneId,
                    SourceBZoneId = _zoneB.ZoneId,
                    Device = device,
                    Allocation = allocation
                };
                return _last;
            }
        }

        public StsSubsystemSnapshot GetSnapshot()
        {
            lock (_gate)
            {
                // 命令会立即改变设备通路（如转电先断开），不能等下一电气步才回读旧快照。
                var device = Device.GetSnapshot();
                return new StsSubsystemSnapshot
                {
                    SourceAZoneId = _zoneA.ZoneId,
                    SourceBZoneId = _zoneB.ZoneId,
                    Device = device,
                    Allocation = StsPowerFlowAllocator.Allocate(device)
                };
            }
        }
    }
}
