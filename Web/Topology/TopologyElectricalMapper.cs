using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Web.Topology
{
    /// <summary>
    /// 把组态工程的母线/电表连线映射到运行时母线 Id，供电表采样与串联设备交换使用。
    /// </summary>
    public static class TopologyElectricalMapper
    {
        public sealed class Mapping
        {
            public IReadOnlyDictionary<string, string> BusRuntimeIds { get; init; } =
                new Dictionary<string, string>();
            /// <summary>站用母线节点 Id → 分段序号（0 基）；仅主变后 35 kV 母线节点收录。</summary>
            public IReadOnlyDictionary<string, int> BusSectionIndices { get; init; } =
                new Dictionary<string, int>();
            public bool HasStationTransformer { get; init; }
        }

        public static Mapping Map(TopologyProject project)
        {
            var busIds = new Dictionary<string, string>(StringComparer.Ordinal);
            var busSectionIndices = new Dictionary<string, int>(StringComparer.Ordinal);
            var stationXfmrs = OrderedStationTransformers(project);
            var stationSectionByNode = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < stationXfmrs.Count; i++)
                stationSectionByNode[stationXfmrs[i].Id] = i;
            bool hasStationXfmr = stationXfmrs.Count > 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            int unit690 = 0;

            foreach (var grid in project.Nodes.Where(n => n.TemplateId == "grid"))
                WalkCore(project, grid.Id, cameFrom: null, xfmrCrossed: 0, passedMainBreaker: false,
                    incomingSplitEar: null, incomingSplitUnit: 0, incomingSplitXfmr: 0,
                    activeStationSection: -1);

            return new Mapping
            {
                BusRuntimeIds = busIds,
                BusSectionIndices = busSectionIndices,
                HasStationTransformer = hasStationXfmr
            };

            void WalkCore(
                TopologyProject p,
                string nodeId,
                string? cameFrom,
                int xfmrCrossed,
                bool passedMainBreaker,
                string? incomingSplitEar,
                int incomingSplitUnit,
                int incomingSplitXfmr,
                int activeStationSection)
            {
                if (!visited.Add(nodeId))
                    return;

                var node = p.Nodes.FirstOrDefault(n => n.Id == nodeId);
                if (node == null)
                    return;

                if (node.TemplateId == "ac_bus")
                {
                    if (!busIds.ContainsKey(node.Id))
                    {
                        string runtimeId = incomingSplitEar == "L"
                            ? RuntimeBusIds.Unit690Ear(incomingSplitUnit, incomingSplitXfmr, right: false)
                            : incomingSplitEar == "R"
                                ? RuntimeBusIds.Unit690Ear(incomingSplitUnit, incomingSplitXfmr, right: true)
                                : AssignBusId(xfmrCrossed, passedMainBreaker, hasStationXfmr,
                                    activeStationSection, ref unit690);
                        busIds[node.Id] = runtimeId;
                        if (RuntimeBusIds.TryParseStationSection(runtimeId, out int sectionIndex))
                            busSectionIndices[node.Id] = sectionIndex;
                    }

                    foreach (var nb in Neighbors(p, node.Id))
                    {
                        if (nb == cameFrom) continue;
                        WalkCore(p, nb, node.Id, xfmrCrossed, passedMainBreaker, null, 0, 0,
                            activeStationSection);
                    }
                    return;
                }

                if (node.TemplateId is "ac_meter" or "load" or "pcs" or "pv_unit" or "diesel_generator" or "sts"
                    or "bms" or "dc_bus" or "emu" or "emu_group")
                    return;

                bool nextMain = passedMainBreaker
                    || (node.TemplateId == "ac_breaker"
                        && TopologyParamHelper.GetBool(node.Parameters, "isMainBreaker"));
                int nextXfmr = xfmrCrossed + (TopologyTemplates.IsTransformerLike(node.TemplateId) ? 1 : 0);
                int splitUnit = TopologyTemplates.IsSplitTransformer(node.TemplateId)
                    ? IndexOfEmuWithPcs(p, TopologyParamHelper.GetString(node.Parameters, "emuId"))
                    : 0;
                int splitXfmr = TopologyTemplates.IsSplitTransformer(node.TemplateId)
                    ? IndexOfSplitOnEmu(p, TopologyParamHelper.GetString(node.Parameters, "emuId"), node.Id)
                    : 0;
                int nextStationSection = activeStationSection;
                if (IsStationTransformer(node) &&
                    stationSectionByNode.TryGetValue(node.Id, out int stationIdx))
                {
                    nextStationSection = stationIdx;
                }

                foreach (var (nb, localPort) in NeighborPorts(p, node.Id))
                {
                    if (nb == cameFrom) continue;
                    string? ear = null;
                    if (TopologyTemplates.IsSplitTransformer(node.TemplateId))
                    {
                        if (TopologyTemplates.IsSplitLeftEarPort(localPort)) ear = "L";
                        else if (TopologyTemplates.IsSplitRightEarPort(localPort)) ear = "R";
                    }
                    WalkCore(p, nb, node.Id, nextXfmr, nextMain, ear, splitUnit, splitXfmr,
                        nextStationSection);
                }
            }
        }

        /// <summary>站用主变按画布 <c>(Y, X, Id)</c> 的稳定顺序；即分段序号顺序（排除 STS 受保护侧降压变）。</summary>
        public static IReadOnlyList<TopologyNode> OrderedStationTransformers(TopologyProject project)
        {
            var protectedXfmrs = TopologyStsOutputAssets.Collect(project).TransformerIds;
            return project.Nodes
                .Where(n => IsStationTransformer(n) && !protectedXfmrs.Contains(n.Id))
                .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// 沿交流连线向上游追溯，解析一个设备/EMU 所接的站用母线分段序号。
        /// 只接受已映射到站用分段的 AC 母线，不会穿过 220 kV 母线返回其它段。
        /// </summary>
        public static int ResolveStationSection(
            TopologyProject project,
            Mapping mapping,
            IEnumerable<string?> seedNodeIds)
        {
            if (mapping.BusSectionIndices.Count == 0)
                return 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (var seed in seedNodeIds)
            {
                if (!string.IsNullOrWhiteSpace(seed) && visited.Add(seed!))
                    queue.Enqueue(seed!);
            }

            while (queue.Count > 0)
            {
                string id = queue.Dequeue();
                var node = project.Nodes.FirstOrDefault(n => n.Id == id);
                if (node == null)
                    continue;
                if (node.TemplateId == "ac_bus")
                {
                    if (mapping.BusSectionIndices.TryGetValue(node.Id, out int section))
                        return section;
                    continue;
                }

                foreach (string nbId in Neighbors(project, node.Id))
                {
                    if (visited.Add(nbId))
                        queue.Enqueue(nbId);
                }
            }
            return 0;
        }

        /// <summary>EMU 内 PCS/单元变连线所在站用分段；找不到时回退第一段。</summary>
        public static int ResolveEmuStationSection(TopologyProject project, Mapping mapping, string emuId)
        {
            var seeds = project.Nodes
                .Where(n => n.TemplateId is "pcs" or "transformer" or "split_transformer"
                    && string.Equals(TopologyParamHelper.GetString(n.Parameters, "emuId"), emuId, StringComparison.Ordinal))
                .Select(n => n.Id)
                .ToList();
            seeds.Add(emuId);
            return ResolveStationSection(project, mapping, seeds);
        }

        /// <summary>组态节点直接相连的 AC 母线映射出的运行时母线 Id；无连线则返回 null。</summary>
        public static string? ResolveNodeConnectedRuntimeBusId(
            TopologyProject project, Mapping mapping, TopologyNode node)
        {
            string? busId = node.TemplateId == "ac_bus"
                ? node.Id
                : Neighbors(project, node.Id)
                    .Select(id => project.Nodes.FirstOrDefault(n => n.Id == id))
                    .FirstOrDefault(n => n?.TemplateId == "ac_bus")?.Id;
            if (busId == null)
                return null;
            return mapping.BusRuntimeIds.TryGetValue(busId, out string? runtimeId) ? runtimeId : null;
        }

        /// <summary>含 PCS 的 EMU 按画布 Y/X 排序后的序号；找不到时返回 0。</summary>
        public static int IndexOfEmuWithPcs(TopologyProject project, string? emuId)
        {
            if (string.IsNullOrWhiteSpace(emuId))
                return 0;
            int idx = 0;
            foreach (var emu in project.Nodes.Where(n => n.TemplateId == "emu").OrderBy(n => n.Y).ThenBy(n => n.X))
            {
                bool hasPcs = project.Nodes.Any(p =>
                    p.TemplateId == "pcs" && TopologyParamHelper.GetString(p.Parameters, "emuId") == emu.Id);
                if (!hasPcs)
                    continue;
                if (string.Equals(emu.Id, emuId, StringComparison.Ordinal))
                    return idx;
                idx++;
            }
            return 0;
        }

        /// <summary>同一 EMU 下双耳变压器按画布 Y/X 的序号；找不到时返回 0。</summary>
        public static int IndexOfSplitOnEmu(TopologyProject project, string? emuId, string xfmrId)
        {
            int idx = 0;
            foreach (var node in project.Nodes
                .Where(n => TopologyTemplates.IsSplitTransformer(n.TemplateId)
                    && string.Equals(TopologyParamHelper.GetString(n.Parameters, "emuId"), emuId, StringComparison.Ordinal))
                .OrderBy(n => n.Y).ThenBy(n => n.X))
            {
                if (string.Equals(node.Id, xfmrId, StringComparison.Ordinal))
                    return idx;
                idx++;
            }

            return 0;
        }

        public static string? ResolveMeterSourceBusId(TopologyProject project, TopologyNode meter)
        {
            var mapping = Map(project);
            var bus = FindConnectedAcBus(project, meter.Id);
            if (bus == null)
                return null;
            return mapping.BusRuntimeIds.TryGetValue(bus.Id, out var runtimeId) ? runtimeId : null;
        }

        public static TopologyNode? FindConnectedAcBus(TopologyProject project, string nodeId)
        {
            foreach (var nbId in Neighbors(project, nodeId))
            {
                var nb = project.Nodes.FirstOrDefault(n => n.Id == nbId);
                if (nb?.TemplateId == "ac_bus")
                    return nb;
            }
            return null;
        }

        public static bool HasStationTransformer(TopologyProject project) =>
            project.Nodes.Any(IsStationTransformer);

        private static bool IsStationTransformer(TopologyNode n) =>
            n.TemplateId == "transformer"
            && string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "emuId"))
            && string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "pvuId"));

        private static string AssignBusId(
            int xfmrCrossed,
            bool passedMainBreaker,
            bool hasStationXfmr,
            int activeStationSection,
            ref int unit690)
        {
            if (xfmrCrossed <= 0)
            {
                if (!passedMainBreaker)
                    return RuntimeBusIds.Grid;
                return hasStationXfmr ? RuntimeBusIds.AfterMainBreaker : RuntimeBusIds.Station35;
            }

            if (xfmrCrossed == 1)
                return activeStationSection >= 0
                    ? RuntimeBusIds.StationSection(activeStationSection)
                    : RuntimeBusIds.Station35;

            int idx = unit690++;
            return RuntimeBusIds.Unit690(idx);
        }

        private static IEnumerable<string> Neighbors(TopologyProject project, string nodeId)
        {
            foreach (var e in project.Edges)
            {
                if (e.FromNodeId == nodeId) yield return e.ToNodeId;
                else if (e.ToNodeId == nodeId) yield return e.FromNodeId;
            }
        }

        private static IEnumerable<(string NodeId, string LocalPortId)> NeighborPorts(
            TopologyProject project, string nodeId)
        {
            foreach (var e in project.Edges)
            {
                if (e.FromNodeId == nodeId) yield return (e.ToNodeId, e.FromPortId);
                else if (e.ToNodeId == nodeId) yield return (e.FromNodeId, e.ToPortId);
            }
        }
    }
}
