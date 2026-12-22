using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Solver;
using EssSimulator.EssDeviceSimModel.Sts;
using log4net;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    /// <summary>
    /// 从 <see cref="ElectricalNetwork"/> 构建径向母线拓扑、功率贡献者与电压 Coupler 链。
    /// </summary>
    public sealed class RadialNetworkGraph
    {
        private readonly ILog _log = LogManager.GetLogger(typeof(RadialNetworkGraph));
        private readonly PccConfig _pccCfg;
        private readonly List<IBusCoupler> _couplers = new();
        private readonly List<StsProtectedLoadBranch> _stsBranches = new();
        private readonly List<IslandLoadBranch> _islandLoads = new();

        public RadialNetworkGraph(
            ElectricalNetwork network,
            PccConfig pccCfg,
            PcsPhysicalConfig pcsCfg,
            IReadOnlyList<Pv.PvUnitDevice>? pvUnits = null,
            Svg.SvgDevice? svg = null,
            DieselGeneratorDevice? dieselGenerator = null)
        {
            Network = network;
            _pccCfg = pccCfg;
            PcsCfg = pcsCfg;

            BusGrid = new ElectricalBusNode(RuntimeBusIds.Grid, pccCfg.NominalLineVoltage);
            BusAfterMainBreaker = new ElectricalBusNode(RuntimeBusIds.AfterMainBreaker, pccCfg.NominalLineVoltage);
            Bus35 = new ElectricalBusNode(RuntimeBusIds.Station35, pccCfg.StationBusNominalLineVoltage);
            Bus35Mains = new ElectricalBusNode(RuntimeBusIds.Station35Mains, pccCfg.StationBusNominalLineVoltage);

            var unitBuses = new List<ElectricalBusNode>();
            var extraBuses = new List<ElectricalBusNode>();
            int unitCount = Math.Max(network.UnitBreakers.Count, network.UnitTransformers.Count);
            for (int u = 0; u < unitCount; u++)
            {
                int xfmrCount = DualEarsAt(network, u).Count;
                if (xfmrCount <= 0)
                {
                    unitBuses.Add(new ElectricalBusNode(RuntimeBusIds.Unit690(u), pcsCfg.AcVoltageNominal));
                    continue;
                }

                unitBuses.Add(new ElectricalBusNode(
                    RuntimeBusIds.Unit690Ear(u, 0, right: false),
                    pcsCfg.AcVoltageNominal));
                extraBuses.Add(new ElectricalBusNode(
                    RuntimeBusIds.Unit690Ear(u, 0, right: true),
                    pcsCfg.AcVoltageNominal));
                for (int t = 1; t < xfmrCount; t++)
                {
                    extraBuses.Add(new ElectricalBusNode(
                        RuntimeBusIds.Unit690Ear(u, t, right: false),
                        pcsCfg.AcVoltageNominal));
                    extraBuses.Add(new ElectricalBusNode(
                        RuntimeBusIds.Unit690Ear(u, t, right: true),
                        pcsCfg.AcVoltageNominal));
                }
            }

            UnitBuses690 = unitBuses;
            ExtraUnitBuses690 = extraBuses;

            RegisterContributors(network, pvUnits, svg, dieselGenerator);
            RegisterVoltageSources(network, dieselGenerator);
            WireCouplers(network);
            _log.Info(
                $"[RadialGraph] 贡献者 35kV={Bus35.Contributors.Count} / 690V={AllUnit690Buses.Sum(b => b.Contributors.Count)}，Coupler={_couplers.Count}，STS={_stsBranches.Count}");
        }

        public ElectricalNetwork Network { get; }
        public PcsPhysicalConfig PcsCfg { get; }
        public ElectricalBusNode BusGrid { get; }
        public ElectricalBusNode BusAfterMainBreaker { get; }
        public ElectricalBusNode Bus35 { get; }
        /// <summary>市电侧 35 kV 等值点：仅用于 STS A 区与汇总，不是新的一次设备。</summary>
        public ElectricalBusNode Bus35Mains { get; }
        public IReadOnlyList<ElectricalBusNode> UnitBuses690 { get; }
        public IReadOnlyList<ElectricalBusNode> ExtraUnitBuses690 { get; }
        public IEnumerable<ElectricalBusNode> AllUnit690Buses => UnitBuses690.Concat(ExtraUnitBuses690);
        public ElectricalBusNode? FindBus(string busId)
        {
            busId = RuntimeBusIds.Canonicalize(busId);
            if (string.Equals(busId, BusGrid.BusId, StringComparison.Ordinal))
                return BusGrid;
            if (string.Equals(busId, BusAfterMainBreaker.BusId, StringComparison.Ordinal))
                return BusAfterMainBreaker;
            if (string.Equals(busId, Bus35.BusId, StringComparison.Ordinal))
                return Bus35;
            if (string.Equals(busId, Bus35Mains.BusId, StringComparison.Ordinal))
                return Bus35Mains;
            return UnitBuses690.Concat(ExtraUnitBuses690)
                .FirstOrDefault(b => string.Equals(b.BusId, busId, StringComparison.Ordinal));
        }

        public IReadOnlyList<StsProtectedLoadBranch> StsBranches => _stsBranches;
        public IReadOnlyList<IslandLoadBranch> IslandLoads => _islandLoads;

        /// <summary>在 BUS_35 上挂接一条可投切孤岛负荷；配置 P/Q 按负荷消耗正数输入。</summary>
        public IslandLoadBranch AttachIslandLoad(IslandLoadConfig config)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (string.IsNullOrWhiteSpace(config.Id))
                throw new ArgumentException("孤岛负荷 Id 不能为空", nameof(config));
            if (_islandLoads.Any(l => string.Equals(l.Id, config.Id, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"孤岛负荷 Id 重复：{config.Id}", nameof(config));
            if (!string.Equals(RuntimeBusIds.Canonicalize(config.BusId), RuntimeBusIds.Station35, StringComparison.Ordinal))
                throw new ArgumentException($"孤岛负荷 {config.Id} 当前只支持 {RuntimeBusIds.Station35}", nameof(config));
            if (!double.IsFinite(config.ActivePowerKw) || config.ActivePowerKw < 0)
                throw new ArgumentOutOfRangeException(nameof(config), $"孤岛负荷 {config.Id} 有功需求必须为非负有限值");
            if (!double.IsFinite(config.ReactivePowerKvar))
                throw new ArgumentOutOfRangeException(nameof(config), $"孤岛负荷 {config.Id} 无功需求必须为有限值");

            var branch = new IslandLoadBranch(config);
            Bus35.RegisterContributor(branch);
            _islandLoads.Add(branch);
            return branch;
        }

        /// <summary>
        /// 挂接一个只带独立受保护负载的 STS 支路；由运行时配置或组态 overlay 接入；
        /// 调用方必须是站级集成层，并给出真正的目标电源接载许可。
        /// </summary>
        public StsProtectedLoadBranch AttachStsBranch(
            string branchId,
            StsDevice device,
            string sourceABusId,
            string sourceBBusId,
            double loadActivePowerKw,
            double loadReactivePowerKvar,
            Func<bool> sourceAAcceptsLoad,
            Func<bool> sourceBAcceptsLoad)
        {
            if (_stsBranches.Any(b => string.Equals(b.BranchId, branchId, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"STS 支路 Id 重复：{branchId}", nameof(branchId));
            var sourceA = FindBus(sourceABusId)
                ?? throw new ArgumentException($"找不到 STS A 输入母线：{sourceABusId}", nameof(sourceABusId));
            var sourceB = FindBus(sourceBBusId)
                ?? throw new ArgumentException($"找不到 STS B 输入母线：{sourceBBusId}", nameof(sourceBBusId));
            var branch = new StsProtectedLoadBranch(
                branchId,
                device,
                sourceA,
                sourceB,
                sourceAAcceptsLoad,
                sourceBAcceptsLoad,
                loadActivePowerKw,
                loadReactivePowerKvar);
            _stsBranches.Add(branch);
            return branch;
        }

        /// <summary>在功率汇总前推进一步所有 STS 支路，使本周期负荷只出现在实际选中母线。</summary>
        public void StepStsBranches(DateTime simulationTime, TimeSpan elapsed)
        {
            foreach (var branch in _stsBranches)
                branch.Step(simulationTime, elapsed);
        }

        public ElectricalBusNode Bus690ForPcsChannel(int channelIndex)
        {
            for (int u = 0; u < UnitBuses690.Count; u++)
            {
                var (baseChannel, pcsCount) = PcsUnitLayout.RangeOfUnit(Network.PcsPerUnit, u);
                if (channelIndex < baseChannel || channelIndex >= baseChannel + pcsCount)
                    continue;
                var split = SplitAssignment(Network, u);
                if (split != null && split.TryGetEar(channelIndex, out int xfmrIndex, out bool right))
                {
                    var ear = FindBus(RuntimeBusIds.Unit690Ear(u, xfmrIndex, right));
                    if (ear != null)
                        return ear;
                }
                return UnitBuses690[u];
            }

            return UnitBuses690.Count > 0 ? UnitBuses690[0] : Bus35;
        }

        /// <summary>从电网母线发起电压传播（并网）。</summary>
        public void PropagateVoltageFromGrid(PropagationSweepContext sweep)
        {
            BusGrid.SetVoltage(
                BusGrid.LineVoltageV,
                BusGrid.FrequencyHz,
                sweep);
            ApplyLocalVoltageSources(sweep);
            Bus35Mains.SetVoltage(Bus35.LineVoltageV, Bus35.FrequencyHz, sweep, notifyCouplers: false);
        }

        /// <summary>离网/主断分：直接设定 35kV 母线并传播至各单元 690V。</summary>
        public void PropagateVoltageIsland(PropagationSweepContext sweep, double bus35LineVoltageV)
        {
            Bus35Mains.SetVoltage(0, 0, sweep, notifyCouplers: false);
            Bus35.SetVoltage(
                bus35LineVoltageV,
                bus35LineVoltageV > 1.0 ? sweep.SystemFrequencyHz : 0,
                sweep);
            ApplyLocalVoltageSources(sweep);
        }

        /// <summary>在各 690V 母线上合并黑启动 PCS 等本地电压源。</summary>
        public void ApplyLocalVoltageSources(PropagationSweepContext sweep)
        {
            Bus35.ApplyLocalVoltageSources(sweep);
            foreach (var bus690 in AllUnit690Buses)
                bus690.ApplyLocalVoltageSources(sweep);
        }

        internal AcInternalQuantities ResolveStationSecondaryCurrent(PropagationSweepContext sweep)
        {
            double v35Estimate = sweep.LastBus35LineVoltageV > 1.0
                ? sweep.LastBus35LineVoltageV
                : sweep.StationBusNominalLineVoltageV;

            return AcQuantityConverter.FromLineVoltageAndPower(
                v35Estimate,
                sweep.Bus35.TotalActivePowerKw,
                sweep.Bus35.TotalReactivePowerKvar,
                ThreePhaseConnection.Star,
                sweep.SystemFrequencyHz);
        }

        private void RegisterContributors(
            ElectricalNetwork network,
            IReadOnlyList<Pv.PvUnitDevice>? pvUnits,
            Svg.SvgDevice? svg,
            DieselGeneratorDevice? dieselGenerator)
        {
            Bus35.RegisterContributor(new LoadBusContributor(network.Load));
            if (svg != null)
                Bus35.RegisterContributor(new SvgBusContributor(svg, Bus35));
            if (pvUnits != null)
            {
                foreach (var pv in pvUnits)
                    Bus35.RegisterContributor(new PvUnitBusContributor(pv));
            }
            if (dieselGenerator != null)
                Bus35.RegisterContributor(new DieselGeneratorBusContributor(dieselGenerator));

            for (int u = 0; u < UnitBuses690.Count; u++)
            {
                var (baseChannel, pcsCount) = PcsUnitLayout.RangeOfUnit(network.PcsPerUnit, u);
                for (int ch = 0; ch < pcsCount; ch++)
                {
                    int idx = baseChannel + ch;
                    if (idx >= network.PcsDevices.Count)
                        continue;

                    Bus690ForPcsChannel(idx).RegisterContributor(new PcsBusContributor(network.PcsDevices[idx]));
                }
            }
        }

        private void RegisterVoltageSources(ElectricalNetwork network, DieselGeneratorDevice? dieselGenerator)
        {
            if (dieselGenerator != null)
                Bus35.RegisterVoltageSource(new DieselGeneratorBusVoltageSource(dieselGenerator));

            for (int u = 0; u < UnitBuses690.Count; u++)
            {
                var (baseChannel, pcsCount) = PcsUnitLayout.RangeOfUnit(network.PcsPerUnit, u);
                for (int ch = 0; ch < pcsCount; ch++)
                {
                    int idx = baseChannel + ch;
                    if (idx >= network.PcsDevices.Count)
                        continue;

                    Bus690ForPcsChannel(idx).RegisterVoltageSource(new PcsBusVoltageSource(network.PcsDevices[idx]));
                }
            }
        }

        private void WireCouplers(ElectricalNetwork network)
        {
            _couplers.Add(new BreakerBusCoupler(
                network.MainBreaker,
                BusGrid,
                network.HasMainTransformer ? BusAfterMainBreaker : Bus35,
                ResolveStationSecondaryCurrent));

            if (network.HasMainTransformer)
            {
                _couplers.Add(new TransformerBusCoupler(
                    network.MainTransformer,
                    BusAfterMainBreaker,
                    Bus35,
                    ResolveStationSecondaryCurrent,
                    sweep => sweep.MainBreakerClosed));
            }

            for (int u = 0; u < UnitBuses690.Count; u++)
            {
                if (u >= network.UnitBreakers.Count)
                    continue;

                var duals = DualEarsAt(network, u);
                if (duals.Count > 0)
                {
                    var pairs = new List<(DualEarTransformerDevice Dual, ElectricalBusNode Left, ElectricalBusNode Right)>();
                    for (int t = 0; t < duals.Count; t++)
                    {
                        var left = FindBus(RuntimeBusIds.Unit690Ear(u, t, right: false));
                        var right = FindBus(RuntimeBusIds.Unit690Ear(u, t, right: true));
                        if (left == null || right == null)
                            continue;
                        pairs.Add((duals[t], left, right));
                    }

                    if (pairs.Count > 0)
                    {
                        _couplers.Add(new DualEarUnitBankCoupler(
                            u,
                            network.UnitBreakers[u],
                            Bus35,
                            pairs));
                    }

                    continue;
                }

                if (u >= network.UnitTransformers.Count)
                    continue;

                _couplers.Add(new UnitBranchCoupler(
                    u,
                    network.UnitBreakers[u],
                    network.UnitTransformers[u],
                    Bus35,
                    UnitBuses690[u]));
            }

            foreach (var coupler in _couplers)
                coupler.Attach();
        }

        private static IReadOnlyList<DualEarTransformerDevice> DualEarsAt(ElectricalNetwork network, int unit) =>
            network.DualEarsOfUnit(unit);

        private static SplitEarAssignment? SplitAssignment(ElectricalNetwork network, int unit) =>
            unit >= 0 && unit < network.SplitEarAssignments.Count
                ? network.SplitEarAssignments[unit]
                : null;
    }
}
