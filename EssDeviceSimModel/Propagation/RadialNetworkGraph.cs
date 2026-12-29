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
        private readonly List<StationSectionRuntime> _stationSections;
        private readonly string _dieselHostBusId;

        public RadialNetworkGraph(
            ElectricalNetwork network,
            PccConfig pccCfg,
            PcsPhysicalConfig pcsCfg,
            IReadOnlyList<Pv.PvUnitDevice>? pvUnits = null,
            Svg.SvgDevice? svg = null,
            DieselGeneratorDevice? dieselGenerator = null,
            string? dieselHostBusId = null)
        {
            Network = network;
            _pccCfg = pccCfg;
            PcsCfg = pcsCfg;
            BusRegistry = new RuntimeBusRegistry();

            BusGrid = BusRegistry.Add(RuntimeBusIds.Grid, "并网点电网母线", pccCfg.NominalLineVoltage, RuntimeBusRole.Grid);
            BusAfterMainBreaker = BusRegistry.Add(RuntimeBusIds.AfterMainBreaker, "主断后 PCC 二次母线", pccCfg.NominalLineVoltage, RuntimeBusRole.PccSecondary);

            _stationSections = BuildStationSections(network);
            var sectionBuses = new List<ElectricalBusNode>();
            for (int s = 0; s < _stationSections.Count; s++)
            {
                var section = _stationSections[s];
                string busId = RuntimeBusIds.StationSection(s);
                double nominalV = s == 0
                    ? pccCfg.StationBusNominalLineVoltage
                    : section.Config.SecondaryVoltage > 1.0
                        ? section.Config.SecondaryVoltage
                        : pccCfg.StationBusNominalLineVoltage;
                string display = _stationSections.Count == 1
                    ? "站用母线"
                    : $"35 kV 第 {s + 1} 段母线（{section.Name}）";
                sectionBuses.Add(BusRegistry.Add(
                    busId, display, nominalV, RuntimeBusRole.Station,
                    string.IsNullOrWhiteSpace(section.TopologyBusId) ? null : section.TopologyBusId));
            }
            StationSectionBuses = sectionBuses;
            Bus35 = sectionBuses[0];
            Bus35Mains = BusRegistry.Add(RuntimeBusIds.Station35Mains, "市电检测等值母线（主断上游）", pccCfg.StationBusNominalLineVoltage, RuntimeBusRole.EquivalentMains);
            _dieselHostBusId = string.IsNullOrWhiteSpace(dieselHostBusId)
                ? RuntimeBusIds.Station35
                : RuntimeBusIds.Canonicalize(dieselHostBusId);
            if (_dieselHostBusId is not (RuntimeBusIds.Station35 or RuntimeBusIds.Station35Mains))
                throw new ArgumentException(
                    $"柴油机 HostBusId 仅支持 {RuntimeBusIds.Station35}（站用母线）或 {RuntimeBusIds.Station35Mains}（直连 STS A 的专用分区），当前为 {dieselHostBusId}",
                    nameof(dieselHostBusId));
            DieselGeneratorBus = dieselGenerator == null
                ? null
                : _dieselHostBusId == RuntimeBusIds.Station35Mains ? Bus35Mains : Bus35;

            var unitBuses = new List<ElectricalBusNode>();
            var extraBuses = new List<ElectricalBusNode>();
            int unitCount = Math.Max(network.UnitBreakers.Count, network.UnitTransformers.Count);
            for (int u = 0; u < unitCount; u++)
            {
                int xfmrCount = DualEarsAt(network, u).Count;
                if (xfmrCount <= 0)
                {
                    unitBuses.Add(BusRegistry.Add(
                        RuntimeBusIds.Unit690(u), $"单元 {u + 1} 低压母线", pcsCfg.AcVoltageNominal, RuntimeBusRole.Unit));
                    continue;
                }

                unitBuses.Add(BusRegistry.Add(
                    RuntimeBusIds.Unit690Ear(u, 0, right: false),
                    $"单元 {u + 1} 双耳变左耳", pcsCfg.AcVoltageNominal, RuntimeBusRole.SplitEar));
                extraBuses.Add(BusRegistry.Add(
                    RuntimeBusIds.Unit690Ear(u, 0, right: true),
                    $"单元 {u + 1} 双耳变右耳", pcsCfg.AcVoltageNominal, RuntimeBusRole.SplitEar));
                for (int t = 1; t < xfmrCount; t++)
                {
                    extraBuses.Add(BusRegistry.Add(
                        RuntimeBusIds.Unit690Ear(u, t, right: false),
                        $"单元 {u + 1} 第 {t + 1} 台双耳变左耳", pcsCfg.AcVoltageNominal, RuntimeBusRole.SplitEar));
                    extraBuses.Add(BusRegistry.Add(
                        RuntimeBusIds.Unit690Ear(u, t, right: true),
                        $"单元 {u + 1} 第 {t + 1} 台双耳变右耳", pcsCfg.AcVoltageNominal, RuntimeBusRole.SplitEar));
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
        public RuntimeBusRegistry BusRegistry { get; }
        public ElectricalBusNode BusGrid { get; }
        public ElectricalBusNode BusAfterMainBreaker { get; }
        public ElectricalBusNode Bus35 { get; }
        /// <summary>全部站用母线分段（索引 0 即 <see cref="Bus35"/>，其后 BUS_35_S2…）。</summary>
        public IReadOnlyList<ElectricalBusNode> StationSectionBuses { get; }
        public IReadOnlyList<StationSectionRuntime> StationSections => _stationSections;
        public bool HasMultipleStationSections => _stationSections.Count > 1;
        /// <summary>市电侧 35 kV 等值点：仅用于 STS A 区与汇总，不是新的一次设备。</summary>
        public ElectricalBusNode Bus35Mains { get; }
        /// <summary>柴油机实际注入/建压的运行时母线；直连 STS A 时为 BUS_35_MAINS 专用分区，否则为 BUS_35。</summary>
        public ElectricalBusNode? DieselGeneratorBus { get; }
        public string DieselHostBusId => _dieselHostBusId;
        public bool DieselOnDedicatedStsSourceBus =>
            DieselGeneratorBus != null && _dieselHostBusId == RuntimeBusIds.Station35Mains;
        public IReadOnlyList<ElectricalBusNode> UnitBuses690 { get; }
        public IReadOnlyList<ElectricalBusNode> ExtraUnitBuses690 { get; }
        public IEnumerable<ElectricalBusNode> AllUnit690Buses => UnitBuses690.Concat(ExtraUnitBuses690);
        public ElectricalBusNode? FindBus(string busId)
        {
            return BusRegistry.Find(busId);
        }

        public ElectricalBusNode StationBusForSection(int sectionIndex)
        {
            if (StationSectionBuses.Count == 0)
                return Bus35;
            return StationSectionBuses[Math.Clamp(sectionIndex, 0, StationSectionBuses.Count - 1)];
        }

        public ElectricalBusNode StationBusForUnit(int unitIndex) =>
            StationBusForSection(Network.StationSectionIndexOfUnit(unitIndex));

        public ElectricalBusNode StationBusForPv(int pvIndex) =>
            StationBusForSection(Network.StationSectionIndexOfPv(pvIndex));

        /// <summary>站用负载接入的运行时母线；多段工程按组态实际连接点，单段保持旧行为挂第一段。</summary>
        public ElectricalBusNode LoadStationBus
        {
            get
            {
                if (!Network.HasMultipleStationSections)
                    return Bus35;
                if (string.IsNullOrWhiteSpace(Network.LoadSourceBusId))
                    return Bus35;
                return FindBus(Network.LoadSourceBusId) ?? Bus35;
            }
        }

        public IReadOnlyList<TransformerDevice> StationTransformers =>
            _stationSections.Select(s => s.Transformer).ToList();

        private static List<StationSectionRuntime> BuildStationSections(ElectricalNetwork network)
        {
            if (network.StationSections is { Count: > 0 })
                return network.StationSections.ToList();

            // 兼容手工构造 ElectricalNetwork 的单段旧夹具/外部嵌入方。
            var cfg = new TransformerConfig
            {
                Present = network.HasMainTransformer,
                PrimaryVoltage = network.MainTransformer.Config.PrimaryNominalLineVoltageV,
                SecondaryVoltage = network.MainTransformer.Config.SecondaryNominalLineVoltageV,
                RatedPower = network.MainTransformer.Config.RatedPowerKva,
                ImpedancePercent = network.MainTransformer.Config.ImpedancePercent,
                NoLoadLoss = network.MainTransformer.Config.NoLoadLossKw * 1000.0,
                LoadLoss = network.MainTransformer.Config.LoadLossKw * 1000.0
            };
            return new List<StationSectionRuntime>
            {
                new()
                {
                    Index = 0,
                    BusId = RuntimeBusIds.Station35,
                    Name = "站用主变",
                    Config = cfg,
                    Transformer = network.MainTransformer
                }
            };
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
            Func<bool> sourceBAcceptsLoad,
            StsProtectedOutputNetworkConfig? outputNetworkConfig = null)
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
                loadReactivePowerKvar,
                outputNetworkConfig);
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
            if (!DieselOnDedicatedStsSourceBus)
                Bus35Mains.SetVoltage(Bus35.LineVoltageV, Bus35.FrequencyHz, sweep, notifyCouplers: false);
        }

        /// <summary>离网/主断分：直接设定 35kV 母线并传播至各单元 690V。</summary>
        public void PropagateVoltageIsland(PropagationSweepContext sweep, double bus35LineVoltageV)
        {
            if (!DieselOnDedicatedStsSourceBus)
                Bus35Mains.SetVoltage(0, 0, sweep, notifyCouplers: false);
            foreach (var stationBus in StationSectionBuses)
            {
                stationBus.SetVoltage(
                    bus35LineVoltageV,
                    bus35LineVoltageV > 1.0 ? sweep.SystemFrequencyHz : 0,
                    sweep);
            }
            ApplyLocalVoltageSources(sweep);
        }

        /// <summary>在各 690V 母线上合并黑启动 PCS 等本地电压源。</summary>
        public void ApplyLocalVoltageSources(PropagationSweepContext sweep)
        {
            foreach (var stationBus in StationSectionBuses)
                stationBus.ApplyLocalVoltageSources(sweep);
            foreach (var bus690 in AllUnit690Buses)
                bus690.ApplyLocalVoltageSources(sweep);
            // 直连 STS A 的柴发独占 BUS_35_MAINS 电源分区，其建压源只作用于该分区。
            if (DieselOnDedicatedStsSourceBus)
                Bus35Mains.ApplyLocalVoltageSources(sweep);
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

        /// <summary>多段模式：某段主变二次电流（本段下游负荷在上一拍/额定母线电压下折算）。</summary>
        internal AcInternalQuantities ResolveStationSectionSecondaryCurrent(
            int sectionIndex, PropagationSweepContext sweep)
        {
            var bus = StationBusForSection(sectionIndex);
            double vEstimate = bus.LineVoltageV > 1.0
                ? bus.LineVoltageV
                : sweep.StationBusNominalLineVoltageV > 1.0
                    ? sweep.StationBusNominalLineVoltageV
                    : bus.NominalLineVoltageV;
            return AcQuantityConverter.FromLineVoltageAndPower(
                vEstimate,
                bus.TotalActivePowerKw,
                bus.TotalReactivePowerKvar,
                ThreePhaseConnection.Star,
                sweep.SystemFrequencyHz);
        }

        /// <summary>
        /// 多段模式：主断后总二次电流 = 各段主变二次电流相量和 + 挂在主断后公共母线的负载。
        /// 以站用额定电压折算后交由主断路器 <c>ReferToRated</c> 折到 220 kV 等级。
        /// </summary>
        internal AcInternalQuantities ResolveStationTotalSecondaryCurrent(PropagationSweepContext sweep)
        {
            double vRef = sweep.StationBusNominalLineVoltageV > 1.0
                ? sweep.StationBusNominalLineVoltageV
                : Bus35.NominalLineVoltageV;
            double real = 0;
            double imag = 0;
            foreach (var bus in StationSectionBuses)
            {
                var phasor = AcQuantityConverter.FromLineVoltageAndPower(
                    vRef,
                    bus.TotalActivePowerKw,
                    bus.TotalReactivePowerKvar,
                    ThreePhaseConnection.Star,
                    sweep.SystemFrequencyHz);
                double rad = phasor.PhaseAngleDeg * Math.PI / 180.0;
                real += phasor.LineCurrentA * Math.Cos(rad);
                imag += phasor.LineCurrentA * Math.Sin(rad);
            }

            // 主断后公共母线上的站用负载不属于任何一段 35 kV 母线；主断/并网点表仍应看到它。
            if (BusAfterMainBreaker.Contributors.Count > 0)
            {
                var loadPhasor = AcQuantityConverter.FromLineVoltageAndPower(
                    vRef,
                    BusAfterMainBreaker.TotalActivePowerKw,
                    BusAfterMainBreaker.TotalReactivePowerKvar,
                    ThreePhaseConnection.Star,
                    sweep.SystemFrequencyHz);
                double rad = loadPhasor.PhaseAngleDeg * Math.PI / 180.0;
                real += loadPhasor.LineCurrentA * Math.Cos(rad);
                imag += loadPhasor.LineCurrentA * Math.Sin(rad);
            }

            return new AcInternalQuantities
            {
                Connection = ThreePhaseConnection.Star,
                LineVoltageV = vRef,
                LineCurrentA = Math.Sqrt(real * real + imag * imag),
                PhaseAngleDeg = real == 0 && imag == 0 ? 0 : Math.Atan2(imag, real) * 180.0 / Math.PI,
                FrequencyHz = sweep.SystemFrequencyHz
            };
        }

        private void RegisterContributors(
            ElectricalNetwork network,
            IReadOnlyList<Pv.PvUnitDevice>? pvUnits,
            Svg.SvgDevice? svg,
            DieselGeneratorDevice? dieselGenerator)
        {
            if (!HasMultipleStationSections)
            {
                // 单段旧行为：全部站级 35 kV 贡献者挂 BUS_35（保持既有行为与测试基线）。
                Bus35.RegisterContributor(new LoadBusContributor(network.Load));
                if (svg != null)
                    Bus35.RegisterContributor(new SvgBusContributor(svg, Bus35));
                if (pvUnits != null)
                {
                    foreach (var pv in pvUnits)
                        Bus35.RegisterContributor(new PvUnitBusContributor(pv));
                }
                if (dieselGenerator != null && DieselGeneratorBus != null)
                    DieselGeneratorBus.RegisterContributor(new DieselGeneratorBusContributor(dieselGenerator));
            }
            else
            {
                // 多段：负载按组态实际母线（主断后公共母线或某段 35 kV）；光伏按所接分段；
                // SVG/柴发/STS 等仍沿用第一段（其组态/运行时配置尚未暴露分段归属）。
                LoadStationBus.RegisterContributor(new LoadBusContributor(network.Load));
                if (svg != null)
                    Bus35.RegisterContributor(new SvgBusContributor(svg, Bus35));
                if (pvUnits != null)
                {
                    for (int i = 0; i < pvUnits.Count; i++)
                        StationBusForPv(i).RegisterContributor(new PvUnitBusContributor(pvUnits[i]));
                }
                if (dieselGenerator != null && DieselGeneratorBus != null)
                    DieselGeneratorBus.RegisterContributor(new DieselGeneratorBusContributor(dieselGenerator));
            }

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
            if (dieselGenerator != null && DieselGeneratorBus != null)
                DieselGeneratorBus.RegisterVoltageSource(
                    new DieselGeneratorBusVoltageSource(dieselGenerator, DieselOnDedicatedStsSourceBus));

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
                sweep => HasMultipleStationSections
                    ? ResolveStationTotalSecondaryCurrent(sweep)
                    : ResolveStationSecondaryCurrent(sweep)));

            if (network.HasMainTransformer)
            {
                if (HasMultipleStationSections)
                {
                    for (int s = 0; s < _stationSections.Count; s++)
                    {
                        int sectionIndex = s;
                        _couplers.Add(new TransformerBusCoupler(
                            _stationSections[s].Transformer,
                            BusAfterMainBreaker,
                            StationSectionBuses[s],
                            sweep => ResolveStationSectionSecondaryCurrent(sectionIndex, sweep),
                            sweep => sweep.MainBreakerClosed));
                    }
                }
                else
                {
                    _couplers.Add(new TransformerBusCoupler(
                        network.MainTransformer,
                        BusAfterMainBreaker,
                        Bus35,
                        ResolveStationSecondaryCurrent,
                        sweep => sweep.MainBreakerClosed));
                }
            }

            for (int u = 0; u < UnitBuses690.Count; u++)
            {
                if (u >= network.UnitBreakers.Count)
                    continue;

                var unitUpstreamBus = StationBusForUnit(u);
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
                            unitUpstreamBus,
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
                    unitUpstreamBus,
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
