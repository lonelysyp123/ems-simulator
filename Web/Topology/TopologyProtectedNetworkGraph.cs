namespace EssSimulator.Web.Topology
{
    /// <summary>保护母线下游一层交流网络（可为二次母线，也可为变压器二次侧直挂的单台设备）。</summary>
    internal sealed class TopologyProtectedBusGraph
    {
        public TopologyNode? Bus { get; set; }
        public TopologyNode? SourceTransformer { get; set; }
        public List<TopologyProtectedBusLink> Links { get; } = new();
    }

    internal sealed class TopologyProtectedBusLink
    {
        public TopologyNode Asset { get; set; } = null!;
        public bool Active { get; set; } = true;
        public TopologyNode? FeederBreaker { get; set; }
        public string[]? AssetPorts { get; set; }
        public TopologyProtectedBusGraph? TransformerSecondary { get; set; }
    }

    /// <summary>
    /// 沿受保护母线、馈线断路器和通用变压器递归展开组态网络。这里只解析连接结构，
    /// 电气能力、电压和资产语义由调用方按同一棵树校验或生成运行时配置。
    /// </summary>
    internal static class TopologyProtectedNetworkGraphBuilder
    {
        private static readonly string[] BusFeederPorts = { "a2", "b2", "c2" };
        private static readonly string[] TransformerSecondaryPorts = { "sec_a", "sec_b", "sec_c" };

        public static bool TryBuild(
            TopologyProject project,
            TopologyNode sts,
            TopologyNode rootBus,
            TopologyNode? outputBreaker,
            out TopologyProtectedBusGraph? graph,
            out StsPortConnectionError? error)
        {
            graph = null;
            error = null;

            foreach (var edge in project.Edges)
            {
                string? otherId = edge.FromNodeId == rootBus.Id ? edge.ToNodeId
                    : edge.ToNodeId == rootBus.Id ? edge.FromNodeId : null;
                if (otherId != sts.Id) continue;
                bool outputPort = edge.FromNodeId == sts.Id
                    ? TopologyStsConnections.OutputPortIds.Contains(edge.FromPortId, StringComparer.Ordinal)
                    : TopologyStsConnections.OutputPortIds.Contains(edge.ToPortId, StringComparer.Ordinal);
                if (!outputPort)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(rootBus)}」只能由 STS「{sts.Label}」的三相输出端口供电，不能接入该 STS 的输入侧或其它路径");
                    return false;
                }
            }

            var path = new HashSet<string>(StringComparer.Ordinal);
            var excluded = new HashSet<string>(StringComparer.Ordinal) { sts.Id };
            if (outputBreaker != null) excluded.Add(outputBreaker.Id);
            return BuildBusLevel(project, rootBus, excluded, path, out graph, out error);
        }

        /// <summary>为直接挂在 STS 输出端（或其输出断路器后）的通用变压器构建二次侧支路。</summary>
        public static bool TryBuildDirectTransformerBranch(
            TopologyProject project,
            TopologyNode transformer,
            out TopologyProtectedBusLink? link,
            out StsPortConnectionError? error)
        {
            link = null;
            error = null;
            if (!IsGenericTransformer(transformer))
            {
                error = new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                    $"变压器「{transformer.Label}」不是独立通用受保护变压器");
                return false;
            }
            var branch = new TopologyProtectedBusLink { Asset = transformer, Active = true };
            if (!AttachTransformerSubtree(
                    project, transformer, new HashSet<string>(StringComparer.Ordinal), branch, out error))
                return false;
            link = branch;
            return true;
        }

        private static bool BuildBusLevel(
            TopologyProject project,
            TopologyNode bus,
            HashSet<string> excluded,
            HashSet<string> path,
            out TopologyProtectedBusGraph? graph,
            out StsPortConnectionError? error)
        {
            graph = null;
            error = null;
            if (!path.Add(bus.Id))
            {
                error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                    $"受保护网络在母线「{BusLabel(bus)}」处形成闭合环路");
                return false;
            }

            graph = new TopologyProtectedBusGraph { Bus = bus };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in project.Edges)
            {
                string? otherId = edge.FromNodeId == bus.Id ? edge.ToNodeId
                    : edge.ToNodeId == bus.Id ? edge.FromNodeId : null;
                if (otherId == null || excluded.Contains(otherId) || !seen.Add(otherId)) continue;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other == null)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(bus)}」下游节点 {otherId} 不存在");
                    return false;
                }

                if (other.TemplateId == "ac_breaker")
                {
                    if (!TopologyStsConnections.TryResolveBreakerGroupTarget(
                            project, bus.Id, BusFeederPorts, other,
                            out var fed, out var fedPorts, out var detail) || fed == null)
                    {
                        error = new StsPortConnectionError("STS_OUTPUT_FEEDER_BREAKER_INVALID",
                            $"受保护母线「{BusLabel(bus)}」的馈线断路器「{other.Label}」必须由母线下侧 A'/B'/C' 三相完整串联到同一支路：{detail}");
                        return false;
                    }
                    var link = new TopologyProtectedBusLink
                    {
                        Asset = fed,
                        Active = TopologyStsConnections.IsClosedAcBreaker(other),
                        FeederBreaker = other,
                        AssetPorts = fedPorts
                    };
                    if (IsGenericTransformer(fed)
                        && !AttachTransformerSubtree(project, fed, path, link, out error))
                        return false;
                    graph.Links.Add(link);
                    continue;
                }

                var direct = new TopologyProtectedBusLink { Asset = other, Active = true };
                if (IsGenericTransformer(other)
                    && !AttachTransformerSubtree(project, other, path, direct, out error))
                    return false;
                graph.Links.Add(direct);
            }
            return true;
        }

        private static bool AttachTransformerSubtree(
            TopologyProject project,
            TopologyNode transformer,
            HashSet<string> path,
            TopologyProtectedBusLink link,
            out StsPortConnectionError? error)
        {
            error = null;
            if (!path.Add(transformer.Id))
            {
                error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                    $"受保护网络在变压器「{transformer.Label}」处形成闭合环路");
                return false;
            }

            var peers = new List<(TopologyNode Node, TopologyPortDef Port, string NodeId, string PortId)>();
            foreach (var phase in new[] { "a", "b", "c" })
            {
                string portId = $"sec_{phase}";
                var edges = project.Edges.Where(e =>
                    (e.FromNodeId == transformer.Id && e.FromPortId == portId)
                    || (e.ToNodeId == transformer.Id && e.ToPortId == portId)).ToList();
                if (edges.Count != 1)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护变压器「{transformer.Label}」二次侧 {portId} 必须恰好连接一台设备");
                    return false;
                }
                var e = edges[0];
                string otherId = e.FromNodeId == transformer.Id ? e.ToNodeId : e.FromNodeId;
                string otherPortId = e.FromNodeId == transformer.Id ? e.ToPortId : e.FromPortId;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                var otherPort = other == null
                    ? null
                    : TopologyTemplates.Get(other.TemplateId)?.Ports.FirstOrDefault(p => p.Id == otherPortId);
                if (other == null || otherPort == null)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护变压器「{transformer.Label}」二次侧 {portId} 的对端设备或端口不存在");
                    return false;
                }
                peers.Add((other, otherPort, otherId, otherPortId));
            }

            if (peers.Any(x => x.Node.TemplateId == "ac_bus"))
            {
                if (peers.Any(x => x.Node.Id != peers[0].Node.Id || x.Node.TemplateId != "ac_bus"))
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护变压器「{transformer.Label}」二次侧三相必须接到同一台二次母线");
                    return false;
                }
                var expectedPhases = new[] { "A", "B", "C" };
                if (peers.Where((x, index) =>
                        !string.Equals(x.Port.Phase, expectedPhases[index], StringComparison.OrdinalIgnoreCase))
                    .Any())
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护变压器「{transformer.Label}」二次侧与母线相位必须按 A/B/C 对应");
                    return false;
                }
                var secBus = peers[0].Node;
                if (!BuildBusLevel(
                        project, secBus, new HashSet<string>(StringComparer.Ordinal) { transformer.Id },
                        path, out var childGraph, out error))
                    return false;
                link.TransformerSecondary = childGraph;
                return true;
            }

            if (peers.Any(x => x.Node.Id != peers[0].Node.Id))
            {
                error = new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                    $"受保护变压器「{transformer.Label}」二次侧三相必须接同一台负载、PCS、光伏 PCS 或光伏单元，若需多支路请先接二次母线");
                return false;
            }
            var direct = peers[0].Node;
            if (direct.TemplateId is not ("load" or "pcs" or "pv_unit" or "pv_pcs"))
            {
                error = new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                    $"受保护变压器「{transformer.Label}」二次侧不能直接连接「{direct.Label}」；请先接一台二次侧三相母线，或直接接负载、PCS、光伏 PCS、光伏单元");
                return false;
            }
            link.TransformerSecondary = new TopologyProtectedBusGraph
            {
                SourceTransformer = transformer,
                Links =
                {
                    new TopologyProtectedBusLink
                    {
                        Asset = direct,
                        Active = true,
                        AssetPorts = peers.Select(x => x.PortId).ToArray()
                    }
                }
            };
            return true;
        }

        private static bool IsGenericTransformer(TopologyNode node) =>
            node.TemplateId == "transformer"
            && string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(node.Parameters, "pvuId"));

        private static string BusLabel(TopologyNode bus) =>
            string.IsNullOrWhiteSpace(bus.Label) ? bus.Id : bus.Label;
    }
}
