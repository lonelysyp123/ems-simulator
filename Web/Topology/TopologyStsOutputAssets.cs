using EssSimulator.Configuration;

namespace EssSimulator.Web.Topology
{
    /// <summary>组态中挂在 STS 受保护输出网络上的资产索引及运行配置生成。</summary>
    internal sealed class TopologyStsOutputAssets
    {
        public HashSet<string> ProtectedBusIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LoadIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PcsIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PvUnitIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PvPcsIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PvGroupIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> TransformerIds { get; } = new(StringComparer.Ordinal);
        public bool HasAny => LoadIds.Count > 0 || PcsIds.Count > 0 || PvUnitIds.Count > 0 || PvPcsIds.Count > 0 || PvGroupIds.Count > 0;

        internal static TopologyStsOutputAssets Collect(TopologyProject project)
        {
            var result = new TopologyStsOutputAssets();
            foreach (var sts in project.Nodes.Where(n => n.TemplateId == TopologyTemplates.StsId))
            {
                var bus = FindProtectedBus(project, sts);
                if (bus == null) continue;
                result.ProtectedBusIds.Add(bus.Id);
                var outputBreaker = FindOutputBreaker(project, sts);
                if (!TopologyProtectedNetworkGraphBuilder.TryBuild(
                        project, sts, bus, outputBreaker, out var graph, out _) || graph == null)
                    continue;
                CollectGraph(graph, result);
            }
            // 直连 STS 输出端口的单台 load（旧受保护负载接法）也必须从站级 Load 中剔除。
            foreach (var sts in project.Nodes.Where(n => n.TemplateId == TopologyTemplates.StsId))
            {
                var target = ResolveOutputEndpoint(project, sts);
                if (target != null)
                    CollectDirectEndpoint(project, target, result);
            }
            return result;
        }

        private static void CollectDirectEndpoint(
            TopologyProject project, TopologyNode target, TopologyStsOutputAssets result)
        {
            if (target.TemplateId == "load")
            {
                result.LoadIds.Add(target.Id);
                return;
            }
            if (target.TemplateId == "pcs")
            {
                result.PcsIds.Add(target.Id);
                return;
            }
            if (target.TemplateId == "pv_unit")
            {
                result.PvUnitIds.Add(target.Id);
                return;
            }
            if (target.TemplateId == "pv_pcs")
            {
                result.PvPcsIds.Add(target.Id);
                return;
            }
            if (target.TemplateId != "transformer") return;
            string pvuId = TopologyParamHelper.GetString(target.Parameters, "pvuId");
            if (!string.IsNullOrWhiteSpace(pvuId))
            {
                result.PvGroupIds.Add(pvuId);
                return;
            }
            if (!TopologyProtectedNetworkGraphBuilder.TryBuildDirectTransformerBranch(
                    project, target, out var link, out _) || link == null)
                return;
            var graph = new TopologyProtectedBusGraph();
            graph.Links.Add(link);
            CollectGraph(graph, result);
        }

        private static void CollectGraph(TopologyProtectedBusGraph graph, TopologyStsOutputAssets result)
        {
            if (graph.Bus != null) result.ProtectedBusIds.Add(graph.Bus.Id);
            foreach (var link in graph.Links)
            {
                var asset = link.Asset;
                if (asset.TemplateId == "load") result.LoadIds.Add(asset.Id);
                else if (asset.TemplateId == "pcs") result.PcsIds.Add(asset.Id);
                else if (asset.TemplateId == "pv_unit") result.PvUnitIds.Add(asset.Id);
                else if (asset.TemplateId == "pv_pcs") result.PvPcsIds.Add(asset.Id);
                else if (asset.TemplateId == "transformer")
                {
                    result.TransformerIds.Add(asset.Id);
                    if (!string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(asset.Parameters, "pvuId")))
                        result.PvGroupIds.Add(TopologyParamHelper.GetString(asset.Parameters, "pvuId"));
                }
                if (link.TransformerSecondary != null)
                    CollectGraph(link.TransformerSecondary, result);
            }
        }

        internal static TopologyNode? FindProtectedBus(TopologyProject project, TopologyNode sts)
        {
            var target = ResolveOutputEndpoint(project, sts);
            return target?.TemplateId == "ac_bus" ? target : null;
        }

        internal static TopologyNode? FindOutputBreaker(TopologyProject project, TopologyNode sts)
        {
            var target = NeighborOnPort(project, sts.Id, "out_a");
            return target?.TemplateId == "ac_breaker" ? target : null;
        }

        internal static TopologyNode? ResolveOutputEndpoint(TopologyProject project, TopologyNode sts)
        {
            var target = NeighborOnPort(project, sts.Id, "out_a");
            if (target?.TemplateId != "ac_breaker") return target;
            if (!TopologyStsConnections.IsClosedAcBreaker(target)) return null;
            return TopologyStsConnections.TryResolveBreakerGroupTarget(
                    project, sts.Id,
                    TopologyStsConnections.OutputPortIds,
                    target, out var endpoint, out _, out _)
                ? endpoint : null;
        }

        internal static StsProtectedOutputNetworkConfig? Build(
            TopologyProject project, TopologyNode sts, int oneBasedIndex)
        {
            if (!TopologyStsConnections.UsesPortConnections(project, sts))
                return null;

            var bus = FindProtectedBus(project, sts);
            if (bus == null)
            {
                var direct = ResolveOutputEndpoint(project, sts);
                if (direct == null) return null;
                TopologyProtectedBusLink? directLink;
                if (direct.TemplateId == "transformer"
                    && string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(direct.Parameters, "pvuId")))
                {
                    if (!TopologyProtectedNetworkGraphBuilder.TryBuildDirectTransformerBranch(
                            project, direct, out directLink, out var directError)
                        || directLink == null)
                        throw new InvalidOperationException(
                            directError?.Message ?? $"STS「{sts.Label}」输出侧变压器支路尚未解析");
                }
                else
                {
                    directLink = new TopologyProtectedBusLink { Asset = direct, Active = true };
                }
                var directGraph = new TopologyProtectedBusGraph { Bus = sts };
                directGraph.Links.Add(directLink);
                string fallback = direct.TemplateId switch
                {
                    "load" => "受保护负载",
                    "pv_unit" or "pv_pcs" => "受保护光伏",
                    "pcs" => "受保护储能",
                    _ => "受保护变压器"
                };
                var directConfig = new StsProtectedOutputNetworkConfig
                {
                    BusId = direct.Id,
                    Name = DisplayName(direct, fallback),
                    AutoBalanceStorageInGridMode = true
                };
                int directAssetIndex = 0;
                var directUsedBms = new HashSet<string>(StringComparer.Ordinal);
                PopulateLevel(
                    project, directGraph, sts, oneBasedIndex, ref directAssetIndex, directUsedBms,
                    directConfig.Loads, directConfig.PvUnits, directConfig.Storages, directConfig.Transformers);
                return directConfig;
            }

            var outputBreaker = FindOutputBreaker(project, sts);
            if (!TopologyProtectedNetworkGraphBuilder.TryBuild(
                    project, sts, bus, outputBreaker, out var graph, out var graphError)
                || graph == null)
                throw new InvalidOperationException(
                    graphError?.Message ?? $"STS「{sts.Label}」受保护输出网络结构尚未解析");

            var config = new StsProtectedOutputNetworkConfig
            {
                BusId = bus.Id,
                Name = DisplayName(bus, "受保护输出母线"),
                AutoBalanceStorageInGridMode = true
            };
            int assetIndex = 0;
            var usedBms = new HashSet<string>(StringComparer.Ordinal);
            PopulateLevel(
                project, graph, sts, oneBasedIndex, ref assetIndex, usedBms,
                config.Loads, config.PvUnits, config.Storages, config.Transformers);
            return config;
        }

        private static void PopulateLevel(
            TopologyProject project,
            TopologyProtectedBusGraph graph,
            TopologyNode sts,
            int oneBasedIndex,
            ref int assetIndex,
            HashSet<string> usedBms,
            List<StsOutputLoadConfig> loads,
            List<StsOutputPvConfig> pvUnits,
            List<StsOutputStorageConfig> storages,
            List<StsOutputTransformerConfig> transformers)
        {
            var neighbors = graph.Links
                .Where(x => x.Active)
                .OrderBy(x => x.Asset.Y).ThenBy(x => x.Asset.X).ThenBy(x => x.Asset.Id, StringComparer.Ordinal)
                .ToList();
            foreach (var link in neighbors)
            {
                var asset = link.Asset;
                assetIndex++;
                if (asset.TemplateId == "load")
                {
                    loads.Add(new StsOutputLoadConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护负载"),
                        ActivePowerKw = Math.Max(0, -TopologyParamHelper.GetDouble(asset.Parameters, "activePowerKw", 0)),
                        ReactivePowerKvar = TopologyParamHelper.GetDouble(asset.Parameters, "reactivePowerKvar", 0)
                    });
                }
                else if (asset.TemplateId == "pv_unit")
                {
                    pvUnits.Add(new StsOutputPvConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护母线光伏"),
                        Unit = TopologyRuntimeConverter.ToPvUnit(asset, oneBasedIndex * 100 + assetIndex)
                    });
                }
                else if (asset.TemplateId == "pv_pcs")
                {
                    pvUnits.Add(new StsOutputPvConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护母线光伏"),
                        Unit = TopologyRuntimeConverter.ToDirectPvPcsUnit(project, asset, oneBasedIndex * 100 + assetIndex)
                    });
                }
                else if (asset.TemplateId == "pcs")
                {
                    storages.Add(BuildStorageConfig(project, asset, usedBms));
                }
                else if (asset.TemplateId == "transformer"
                    && !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(asset.Parameters, "pvuId")))
                {
                    string pvuId = TopologyParamHelper.GetString(asset.Parameters, "pvuId");
                    var group = TopologyValidator.ListPvBranches(project)
                        .FirstOrDefault(g => g.Unit.Id == pvuId);
                    if (group.Unit == null) continue;
                    var unitConfig = TopologyRuntimeConverter.ToPvBranchUnit(project, group, oneBasedIndex * 100 + assetIndex);
                    pvUnits.Add(new StsOutputPvConfig
                    {
                        Id = group.Unit.Id,
                        Name = DisplayName(group.Unit, "受保护母线光伏"),
                        Unit = unitConfig
                    });
                }
                else if (asset.TemplateId == "transformer")
                {
                    var secondary = link.TransformerSecondary;
                    var transformerConfig = new StsOutputTransformerConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护支路变压器"),
                        PrimaryBusId = graph.Bus?.Id ?? "",
                        SecondaryBusId = secondary?.Bus?.Id ?? $"{asset.Id}:secondary",
                        SecondaryBusName = secondary?.Bus != null
                            ? DisplayName(secondary.Bus, "二次母线")
                            : $"{DisplayName(asset, "受保护支路变压器")}二次侧",
                        PrimaryVoltageV = TopologyParamHelper.GetDouble(asset.Parameters, "primaryVoltage", 0),
                        SecondaryVoltageV = TopologyParamHelper.GetDouble(asset.Parameters, "secondaryVoltage", 0),
                        RatedPowerKva = TopologyParamHelper.GetDouble(asset.Parameters, "ratedPowerKva", 0),
                        NoLoadLossKw = TopologyParamHelper.GetDouble(asset.Parameters, "noLoadLossW", 0) / 1000.0,
                        LoadLossKw = TopologyParamHelper.GetDouble(asset.Parameters, "loadLossW", 0) / 1000.0,
                        ImpedancePercent = TopologyParamHelper.GetDouble(asset.Parameters, "impedancePercent", 0)
                    };
                    if (secondary != null)
                    {
                        PopulateLevel(
                            project, secondary, sts, oneBasedIndex, ref assetIndex, usedBms,
                            transformerConfig.Loads, transformerConfig.PvUnits,
                            transformerConfig.Storages, transformerConfig.Transformers);
                    }
                    transformers.Add(transformerConfig);
                }
            }
        }

        private static StsOutputStorageConfig BuildStorageConfig(
            TopologyProject project, TopologyNode asset, HashSet<string> usedBms)
        {
            double rated = TopologyParamHelper.GetDouble(asset.Parameters, "pcsRatedPowerKw", 1725);
            double max = TopologyParamHelper.GetDouble(asset.Parameters, "pcsMaxPowerKw", rated * 1.1);
            if (max < rated) max = rated;
            double eff = TopologyParamHelper.GetDouble(asset.Parameters, "pcsEfficiency", 0.99);
            var bmsNode = TopologyRuntimeConverter.FindBmsForPcs(project, asset.Id)
                .FirstOrDefault(b => !usedBms.Contains(b.Id));
            if (bmsNode != null) usedBms.Add(bmsNode.Id);
            var bms = TopologyRuntimeConverter.ToBmsConfig(bmsNode, $"BMS-{asset.Id}");
            double energyKwh = Math.Max(0, bms.ClusterCount)
                * Math.Max(1, bms.PackCount)
                * Math.Max(1, bms.CellSeriesCount)
                * Math.Max(1, bms.CellParallelCount)
                * Math.Max(0, bms.CellNominalVoltage)
                * Math.Max(0, bms.CellNominalCapacity) / 1000.0;
            const double maxRate = 0.5;
            double batteryPower = Math.Max(0, energyKwh) * maxRate;
            return new StsOutputStorageConfig
            {
                Id = asset.Id,
                Name = DisplayName(asset, "受保护母线储能"),
                RatedPowerKw = Math.Max(1, rated),
                MaxPowerKw = Math.Max(1, max),
                RatedEnergyKwh = energyKwh,
                InitialSoc = Math.Clamp(bms.CellInitialSoc, 0, 1),
                MinSoc = 0.10,
                MaxSoc = 0.95,
                Efficiency = Math.Clamp(eff, 0.01, 1),
                MaxChargeRate = maxRate,
                MaxChargePowerKw = Math.Min(max, batteryPower),
                MaxDischargePowerKw = Math.Min(max, batteryPower),
                GridFormingEnabled = TopologyParamHelper.GetBool(asset.Parameters, "allowGridForming", true)
            };
        }

        private static TopologyNode? NeighborOnPort(TopologyProject project, string nodeId, string portId)
        {
            foreach (var edge in project.Edges)
            {
                string? otherId = null;
                if (edge.FromNodeId == nodeId && edge.FromPortId == portId) otherId = edge.ToNodeId;
                else if (edge.ToNodeId == nodeId && edge.ToPortId == portId) otherId = edge.FromNodeId;
                if (otherId == null) continue;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other != null) return other;
            }
            return null;
        }

        private static string DisplayName(TopologyNode node, string fallback)
        {
            var name = TopologyParamHelper.GetString(node.Parameters, "name");
            return !string.IsNullOrWhiteSpace(node.Label) ? node.Label!
                : !string.IsNullOrWhiteSpace(name) ? name
                : fallback;
        }
    }
}
