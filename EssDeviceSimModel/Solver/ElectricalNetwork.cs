using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Interface;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Solver
{
    /// <summary>
    /// 电气拓扑运行时容器：持有设备实例与求解器。
    /// </summary>
    public sealed class ElectricalNetwork
    {
        public NetworkTopology Topology { get; init; } = new();
        public GridSimulator Grid { get; init; } = null!;
        public BreakerSimulator MainBreaker { get; init; } = null!;
        public TransformerDevice MainTransformer { get; init; } = null!;
        /// <summary>
        /// 站用母线分段（每段含一台主变和一个运行时母线节点）。旧夹具为空时由径向图按
        /// <see cref="MainTransformer"/> + <c>BUS_35</c> 回退为单段。
        /// </summary>
        public IReadOnlyList<StationSectionRuntime> StationSections { get; init; } = Array.Empty<StationSectionRuntime>();
        /// <summary>各储能单元所属站用分段序号（0 基），与 <see cref="UnitBreakers"/> 对齐。</summary>
        public IReadOnlyList<int> UnitStationSectionIndices { get; init; } = Array.Empty<int>();
        /// <summary>各光伏单元所属站用分段序号（0 基），与 PvUnits 顺序对齐。</summary>
        public IReadOnlyList<int> PvStationSectionIndices { get; init; } = Array.Empty<int>();
        /// <summary>站用负载接入的运行时母线 Id；空表示旧行为挂第一段 35 kV 母线。</summary>
        public string LoadSourceBusId { get; init; } = "";
        public bool HasMultipleStationSections => StationSections.Count > 1;

        public int StationSectionIndexOfUnit(int unitIndex)
        {
            int count = StationSections.Count;
            if (count <= 0)
                return 0;
            int index = unitIndex >= 0 && unitIndex < UnitStationSectionIndices.Count
                ? UnitStationSectionIndices[unitIndex]
                : 0;
            return Math.Clamp(index, 0, count - 1);
        }

        public int StationSectionIndexOfPv(int pvIndex)
        {
            int count = StationSections.Count;
            if (count <= 0)
                return 0;
            int index = pvIndex >= 0 && pvIndex < PvStationSectionIndices.Count
                ? PvStationSectionIndices[pvIndex]
                : 0;
            return Math.Clamp(index, 0, count - 1);
        }

        public int LoadStationSectionIndex =>
            RuntimeBusIds.TryParseStationSection(LoadSourceBusId, out int section) ? section : 0;
        public bool LoadOnAfterMainBreaker =>
            string.Equals(RuntimeBusIds.Canonicalize(LoadSourceBusId), RuntimeBusIds.AfterMainBreaker, StringComparison.Ordinal);
        public LoadDevice Load { get; init; } = null!;
        public MeterSimulator PccMeter { get; init; } = null!;
        /// <summary>组态三相电表运行时实例（只读测量，不参与潮流/电压传播）；按 simMeter 序号排列。</summary>
        public IReadOnlyList<MeterSimulator> Meters { get; init; } = Array.Empty<MeterSimulator>();
        public IReadOnlyList<BreakerSimulator> UnitBreakers { get; init; } = Array.Empty<BreakerSimulator>();
        public IReadOnlyList<TransformerDevice> UnitTransformers { get; init; } = Array.Empty<TransformerDevice>();
        /// <summary>与单元对齐；每单元 0～2 台双耳箱变（空列表表示走两绕组单元变）。</summary>
        public IReadOnlyList<IReadOnlyList<DualEarTransformerDevice>> DualEarTransformers { get; init; } =
            Array.Empty<IReadOnlyList<DualEarTransformerDevice>>();
        /// <summary>与单元对齐；双耳单元的 PCS 通道（全局 0 基）分耳，非双耳为 null。</summary>
        public IReadOnlyList<SplitEarAssignment?> SplitEarAssignments { get; init; } =
            Array.Empty<SplitEarAssignment?>();

        public IReadOnlyList<DualEarTransformerDevice> DualEarsOfUnit(int unit) =>
            unit >= 0 && unit < DualEarTransformers.Count
                ? DualEarTransformers[unit]
                : Array.Empty<DualEarTransformerDevice>();
        public IReadOnlyList<PcsDevice> PcsDevices { get; init; } = Array.Empty<PcsDevice>();
        public IReadOnlyList<BmsRackDevice> BmsDevices { get; init; } = Array.Empty<BmsRackDevice>();
        public IReadOnlyList<DcLink> DcLinks { get; init; } = Array.Empty<DcLink>();

        /// <summary>各储能单元下属 PCS 台数（缺失时求解器按每单元 2 台回退）。</summary>
        public IReadOnlyList<int> PcsPerUnit { get; init; } = Array.Empty<int>();

        /// <summary>指定单元第一台 PCS 的全局通道索引（0 基）。</summary>
        public int PcsBaseIndexOfUnit(int unit) => PcsUnitLayout.BaseIndexOfUnit(PcsPerUnit, unit);

        /// <summary>指定单元下属 PCS 台数。</summary>
        public int PcsCountOfUnit(int unit) => PcsUnitLayout.CountOfUnit(PcsPerUnit, unit);

        /// <summary>测试夹具求解器；生产路径不构造，保持 null。</summary>
        public INetworkSolver? Solver { get; set; }

        public double PccLineVoltageV { get; internal set; }
        public double StationBus35LineVoltageV { get; internal set; }
        /// <summary>组态是否包含站用主变；false 时主断下游即站用母线。</summary>
        public bool HasMainTransformer { get; init; } = true;

        /// <summary>当前步系统唯一频率（Hz），由 <see cref="SystemFrequencyResolver"/> 每步刷新。</summary>
        public double SystemFrequencyHz { get; internal set; }

        public ElectricalBus? GetBus(string busId) =>
            Topology.Buses.FirstOrDefault(b => b.BusId == busId);
    }
}
