using EssSimulator.Configuration;

namespace EssSimulator.Web.Topology
{
    /// <summary>组态中挂在 STS 受保护输出母线上的资产索引及运行配置生成。</summary>
    internal sealed class TopologyStsOutputAssets
    {
        public HashSet<string> ProtectedBusIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LoadIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PcsIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PvUnitIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PvGroupIds { get; } = new(StringComparer.Ordinal);
        public bool HasAny => LoadIds.Count > 0 || PcsIds.Count > 0 || PvUnitIds.Count > 0 || PvGroupIds.Count > 0;

        internal static TopologyStsOutputAssets Collect(TopologyProject project)
        {
            var result = new TopologyStsOutputAssets();
            foreach (var sts in project.Nodes.Where(n => n.TemplateId == TopologyTemplates.StsId))
            {
                var bus = FindProtectedBus(project, sts);
                if (bus == null) continue;
                result.ProtectedBusIds.Add(bus.Id);
                foreach (var (asset, _) in ProtectedBusAssets(project, bus, sts))
                {
                    if (asset.TemplateId == "load") result.LoadIds.Add(asset.Id);
                    else if (asset.TemplateId == "pcs") result.PcsIds.Add(asset.Id);
                    else if (asset.TemplateId == "pv_unit") result.PvUnitIds.Add(asset.Id);
                    else if (asset.TemplateId == "transformer"
                        && !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(asset.Parameters, "pvuId")))
                        result.PvGroupIds.Add(TopologyParamHelper.GetString(asset.Parameters, "pvuId"));
                }
            }
            // 直连 STS 输出端口的单台 load（旧受保护负载接法）也必须从站级 Load 中剔除。
            foreach (var sts in project.Nodes.Where(n => n.TemplateId == TopologyTemplates.StsId))
            {
                var target = ResolveOutputEndpoint(project, sts);
                if (target?.TemplateId == "load") result.LoadIds.Add(target.Id);
            }
            return result;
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
                var directLoad = ResolveOutputEndpoint(project, sts);
                if (directLoad?.TemplateId != "load") return null;
                return new StsProtectedOutputNetworkConfig
                {
                    BusId = directLoad.Id,
                    Name = DisplayName(directLoad, "受保护负载"),
                    Loads =
                    {
                        new StsOutputLoadConfig
                        {
                            Id = directLoad.Id,
                            Name = DisplayName(directLoad, "受保护负载"),
                            ActivePowerKw = Math.Max(0, -TopologyParamHelper.GetDouble(directLoad.Parameters, "activePowerKw", 0)),
                            ReactivePowerKvar = TopologyParamHelper.GetDouble(directLoad.Parameters, "reactivePowerKvar", 0)
                        }
                    }
                };
            }

            var config = new StsProtectedOutputNetworkConfig
            {
                BusId = bus.Id,
                Name = DisplayName(bus, "受保护输出母线"),
                AutoBalanceStorageInGridMode = true
            };
            var neighbors = ProtectedBusAssets(project, bus, sts)
                .Where(x => x.Active)
                .Select(x => x.Node)
                .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id, StringComparer.Ordinal)
                .ToList();
            int assetIndex = 0;
            var usedBms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in neighbors)
            {
                assetIndex++;
                if (asset.TemplateId == "load")
                {
                    config.Loads.Add(new StsOutputLoadConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护负载"),
                        ActivePowerKw = Math.Max(0, -TopologyParamHelper.GetDouble(asset.Parameters, "activePowerKw", 0)),
                        ReactivePowerKvar = TopologyParamHelper.GetDouble(asset.Parameters, "reactivePowerKvar", 0)
                    });
                }
                else if (asset.TemplateId == "pv_unit")
                {
                    config.PvUnits.Add(new StsOutputPvConfig
                    {
                        Id = asset.Id,
                        Name = DisplayName(asset, "受保护母线光伏"),
                        Unit = TopologyRuntimeConverter.ToPvUnit(asset, oneBasedIndex * 100 + assetIndex)
                    });
                }
                else if (asset.TemplateId == "pcs")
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
                    config.Storages.Add(new StsOutputStorageConfig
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
                    });
                }
                else if (asset.TemplateId == "transformer"
                    && !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(asset.Parameters, "pvuId")))
                {
                    string pvuId = TopologyParamHelper.GetString(asset.Parameters, "pvuId");
                    var group = TopologyValidator.ListPvBranches(project)
                        .FirstOrDefault(g => g.Unit.Id == pvuId);
                    if (group == null) continue;
                    var unitConfig = TopologyRuntimeConverter.ToPvBranchUnit(project, group, oneBasedIndex * 100 + assetIndex);
                    config.PvUnits.Add(new StsOutputPvConfig
                    {
                        Id = group.Unit.Id,
                        Name = DisplayName(group.Unit, "受保护母线光伏"),
                        Unit = unitConfig
                    });
                }
            }
            return config;
        }

        /// <summary>
        /// 保护母线的直接支路及经下侧三相馈线断路器连接的支路。分闸馈线仍纳入排除站级发电集合，但 Active=false 不参与运行。
        /// </summary>
        private static List<(TopologyNode Node, bool Active)> ProtectedBusAssets(
            TopologyProject project, TopologyNode bus, TopologyNode sts)
        {
            var result = new List<(TopologyNode, bool)>();
            var outputBreaker = FindOutputBreaker(project, sts);
            foreach (var neighbor in DirectNeighbors(project, bus.Id))
            {
                if (neighbor.TemplateId != "ac_breaker")
                {
                    result.Add((neighbor, true));
                    continue;
                }
                if (outputBreaker != null && neighbor.Id == outputBreaker.Id)
                    continue;
                if (!TopologyStsConnections.TryResolveBreakerGroupTarget(
                        project, bus.Id, new[] { "a2", "b2", "c2" }, neighbor,
                        out var fed, out _, out _) || fed == null)
                    continue;
                if (result.All(x => x.Item1.Id != fed.Id))
                    result.Add((fed, TopologyStsConnections.IsClosedAcBreaker(neighbor)));
            }
            return result;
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

        private static List<TopologyNode> DirectNeighbors(TopologyProject project, string nodeId)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in project.Edges)
            {
                if (edge.FromNodeId == nodeId) ids.Add(edge.ToNodeId);
                else if (edge.ToNodeId == nodeId) ids.Add(edge.FromNodeId);
            }
            return project.Nodes.Where(n => ids.Contains(n.Id)).ToList();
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
