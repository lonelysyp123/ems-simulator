namespace EssSimulator.Web.Topology
{
    public static partial class TopologyValidator
    {
        /// <summary>双耳左右耳禁止接到同一 AC 母线；同一耳三相须接同一母线。</summary>
        private static TopologyValidationResult ValidateSplitTransformerEarBuses(
            TopologyProject project,
            TopologyNode a, TopologyPortDef aPort,
            TopologyNode b, TopologyPortDef bPort,
            TopologyEdge newEdge)
        {
            TopologyNode? xfmr = null;
            TopologyPortDef? xfmrPort = null;
            TopologyNode? bus = null;

            if (TopologyTemplates.IsSplitTransformer(a.TemplateId) && b.TemplateId == "ac_bus")
            { xfmr = a; xfmrPort = aPort; bus = b; }
            else if (TopologyTemplates.IsSplitTransformer(b.TemplateId) && a.TemplateId == "ac_bus")
            { xfmr = b; xfmrPort = bPort; bus = a; }
            else return Ok();

            bool left = TopologyTemplates.IsSplitLeftEarPort(xfmrPort!.Id);
            bool right = TopologyTemplates.IsSplitRightEarPort(xfmrPort.Id);
            if (!left && !right)
                return Ok();

            string thisPrefix = left ? "ear_l_" : "ear_r_";
            string otherPrefix = left ? "ear_r_" : "ear_l_";

            foreach (var e in project.Edges)
            {
                if (e.Id == newEdge.Id) continue;
                string? xfmrPortId = null;
                string? otherId = null;
                if (e.FromNodeId == xfmr!.Id) { xfmrPortId = e.FromPortId; otherId = e.ToNodeId; }
                else if (e.ToNodeId == xfmr.Id) { xfmrPortId = e.ToPortId; otherId = e.FromNodeId; }
                else continue;

                var otherNode = FindNode(project, otherId);
                if (otherNode?.TemplateId != "ac_bus") continue;

                if (xfmrPortId!.StartsWith(otherPrefix, StringComparison.OrdinalIgnoreCase)
                    && otherNode.Id == bus!.Id)
                {
                    return Fail(
                        "SPLIT_XFMR_EARS_SAME_BUS",
                        $"双耳变压器「{xfmr.Label}」左右耳不能接到同一母线「{bus.Label}」",
                        newEdge.Id);
                }

                if (xfmrPortId.StartsWith(thisPrefix, StringComparison.OrdinalIgnoreCase)
                    && otherNode.Id != bus!.Id)
                {
                    return Fail(
                        "SPLIT_XFMR_EAR_MULTI_BUS",
                        $"双耳变压器「{xfmr.Label}」同一耳的三相须接到同一母线",
                        newEdge.Id);
                }
            }

            return Ok();
        }

        private static bool IsAcFeederUnit(string templateId) =>
            templateId == "pcs" || templateId == "pv_unit" || templateId == "pv_pcs"
            || templateId == TopologyTemplates.DieselGeneratorId;

        private static TopologyValidationResult ValidateEmuBusVoltage(
            TopologyNode a, TopologyTemplate aTpl, TopologyPortDef aPort,
            TopologyNode b, TopologyTemplate bTpl, TopologyPortDef bPort,
            TopologyEdge newEdge)
        {
            TopologyNode? unit = null; TopologyPortDef? unitPort = null; TopologyNode? bus = null;
            if (IsAcFeederUnit(a.TemplateId) && b.TemplateId == "ac_bus")
            { unit = a; unitPort = aPort; bus = b; }
            else if (IsAcFeederUnit(b.TemplateId) && a.TemplateId == "ac_bus")
            { unit = b; unitPort = bPort; bus = a; }
            else return Ok();

            if (!unitPort!.Kind.StartsWith("ac")) return Ok();

            double unitV = PortVoltage(unit!, unitPort);
            double busV = TopologyParamHelper.GetDouble(bus!.Parameters, "nominalVoltage", 0);
            if (busV > 1 && !VoltageMatches(busV, unitV))
            {
                bool pv = unit.TemplateId is "pv_unit" or "pv_pcs";
                bool diesel = unit.TemplateId == TopologyTemplates.DieselGeneratorId;
                string kind = diesel ? "柴发" : unit.TemplateId == "pv_pcs" ? "光伏 PCS" : pv ? "光伏单元" : "PCS";
                return Fail(
                    diesel ? "DIESEL_BUS_MISMATCH" : pv ? "PV_BUS_MISMATCH" : "PCS_BUS_MISMATCH",
                    $"{kind}「{unit.Label}」交流侧 {unitV:0.##} V 与母线「{bus.Label}」{busV:0.##} V 不匹配",
                    newEdge.Id);
            }

            return Ok();
        }

        /// <summary>
        /// 断路器/电表/变压器绑定 EMU 校验：绑定可选，但已选 emuId 必须有效，且同一 EMU 下断路器/电表各至多 1 台。
        /// 变压器不限台数（实际电站常见多台单元变）。已选 groupId 的设备属组级绑定，不参与 EMU 级计数。校验通过返回 null。
        /// </summary>
        private static TopologyValidationResult? ValidateEmuDeviceBindings(
            TopologyProject project, HashSet<string> emuIds, List<string> details)
        {
            foreach (var (templateId, deviceLabel, dupCode) in new[]
            {
                ("ac_breaker", "断路器", "EMU_BREAKER_DUPLICATE")
            })
            {
                var bound = project.Nodes
                    .Where(n => n.TemplateId == templateId)
                    .Where(n => !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "emuId")))
                    .Where(n => string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "groupId")))
                    .ToList();

                var orphan = bound.Where(n => !emuIds.Contains(TopologyParamHelper.GetString(n.Parameters, "emuId"))).ToList();
                if (orphan.Count > 0)
                {
                    details.Add($"以下{deviceLabel}选择了不存在的所属 EMU 储能单元：{string.Join("、", orphan.Select(n => n.Label))}");
                    return Fail("EMU_DEVICE_UNASSIGNED", $"{deviceLabel}选择的所属 EMU 储能单元须为工程内存在的 EMU",
                        details: details, problemNodeIds: orphan.Select(n => n.Id).ToList());
                }

                var dupGroups = bound
                    .GroupBy(n => TopologyParamHelper.GetString(n.Parameters, "emuId"))
                    .Where(g => g.Count() > 1)
                    .ToList();
                if (dupGroups.Count > 0)
                {
                    var emuLabel = project.Nodes.Where(n => n.TemplateId == "emu").ToDictionary(n => n.Id, n => n.Label);
                    foreach (var g in dupGroups)
                    {
                        var name = emuLabel.TryGetValue(g.Key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : g.Key;
                        details.Add($"EMU「{name}」绑定了 {g.Count()} 台{deviceLabel}：{string.Join("、", g.Select(n => n.Label))}");
                    }
                    return Fail(dupCode, $"每个 EMU 储能单元至多绑定 1 台{deviceLabel}",
                        details: details, problemNodeIds: dupGroups.SelectMany(g => g.Select(n => n.Id)).ToList());
                }
            }

            return null;
        }

        /// <summary>
        /// 双耳变压器归属 EMU 可选；已选时每个 EMU 至多 2 台（含组级绑定）。
        /// </summary>
        private static TopologyValidationResult? ValidateSplitTransformerBindings(
            TopologyProject project, HashSet<string> emuIds, List<string> details)
        {
            var splits = project.Nodes.Where(n => TopologyTemplates.IsSplitTransformer(n.TemplateId)).ToList();
            if (splits.Count == 0)
                return null;

            var dupGroups = splits
                .Where(n => emuIds.Contains(TopologyParamHelper.GetString(n.Parameters, "emuId")))
                .GroupBy(n => TopologyParamHelper.GetString(n.Parameters, "emuId"))
                .Where(g => g.Count() > TopologyTemplates.MaxSplitTransformersPerEmu)
                .ToList();
            if (dupGroups.Count > 0)
            {
                var emuLabel = project.Nodes.Where(n => n.TemplateId == "emu").ToDictionary(n => n.Id, n => n.Label);
                foreach (var g in dupGroups)
                {
                    var name = emuLabel.TryGetValue(g.Key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : g.Key;
                    details.Add($"EMU「{name}」绑定了 {g.Count()} 台双耳变压器：{string.Join("、", g.Select(n => n.Label))}");
                }
                return Fail("SPLIT_XFMR_EMU_DUPLICATE",
                    $"每个 EMU 储能单元至多绑定 {TopologyTemplates.MaxSplitTransformersPerEmu} 台双耳变压器",
                    details: details, problemNodeIds: dupGroups.SelectMany(g => g.Select(n => n.Id)).ToList());
            }

            return null;
        }

        /// <summary>同一 EMU 下两台双耳变压器不得共用同一 PCS 支路。</summary>
        private static TopologyValidationResult? ValidateSplitTransformerPcsOverlap(
            TopologyProject project, List<string> details)
        {
            var splits = project.Nodes
                .Where(n => TopologyTemplates.IsSplitTransformer(n.TemplateId))
                .GroupBy(n => TopologyParamHelper.GetString(n.Parameters, "emuId"), StringComparer.Ordinal)
                .Where(g => g.Count() >= 2)
                .ToList();
            if (splits.Count == 0)
                return null;

            foreach (var emuGroup in splits)
            {
                var xfmrs = emuGroup.OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
                var pcsSets = xfmrs.Select(x => PcsIdsOnSplitEars(project, x)).ToList();
                for (int i = 0; i < xfmrs.Count; i++)
                {
                    for (int j = i + 1; j < xfmrs.Count; j++)
                    {
                        var overlap = pcsSets[i].Intersect(pcsSets[j], StringComparer.Ordinal).ToList();
                        if (overlap.Count == 0)
                            continue;

                        var labels = overlap
                            .Select(id => project.Nodes.FirstOrDefault(n => n.Id == id)?.Label ?? id)
                            .ToList();
                        details.Add(
                            $"双耳变压器「{xfmrs[i].Label}」与「{xfmrs[j].Label}」共用 PCS：{string.Join("、", labels)}");
                        return Fail("SPLIT_XFMR_PCS_OVERLAP",
                            "同一 EMU 下两台双耳变压器不得接到同一 PCS 支路",
                            details: details,
                            problemNodeIds: xfmrs.Select(x => x.Id).Concat(overlap).Distinct().ToList());
                    }
                }
            }

            return null;
        }

        private static HashSet<string> PcsIdsOnSplitEars(TopologyProject project, TopologyNode split)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (bool left in new[] { true, false })
            {
                var bus = FindSplitEarBus(project, split.Id, left);
                if (bus == null)
                    continue;
                foreach (var nbId in SplitNeighbors(project, bus.Id))
                {
                    var nb = project.Nodes.FirstOrDefault(n => n.Id == nbId);
                    if (nb?.TemplateId == "pcs")
                        ids.Add(nb.Id);
                }
            }

            return ids;
        }

        private static TopologyNode? FindSplitEarBus(TopologyProject project, string xfmrId, bool left)
        {
            foreach (var e in project.Edges)
            {
                string? xfmrPort;
                string otherId;
                if (e.FromNodeId == xfmrId) { xfmrPort = e.FromPortId; otherId = e.ToNodeId; }
                else if (e.ToNodeId == xfmrId) { xfmrPort = e.ToPortId; otherId = e.FromNodeId; }
                else continue;

                bool match = left
                    ? TopologyTemplates.IsSplitLeftEarPort(xfmrPort)
                    : TopologyTemplates.IsSplitRightEarPort(xfmrPort);
                if (!match) continue;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other?.TemplateId == "ac_bus")
                    return other;
            }

            return null;
        }

        private static IEnumerable<string> SplitNeighbors(TopologyProject project, string nodeId)
        {
            foreach (var e in project.Edges)
            {
                if (e.FromNodeId == nodeId) yield return e.ToNodeId;
                else if (e.ToNodeId == nodeId) yield return e.FromNodeId;
            }
        }

        /// <summary>
        /// EMU 分组绑定校验：已选 groupId 的设备须指向存在的分组（GROUP_UNASSIGNED），
        /// 分组所属 EMU 须有效且与设备自身 emuId 一致（GROUP_EMU_MISMATCH），
        /// 每个分组下断路器至多 1 台（EMU_GROUP_BREAKER_DUPLICATE），变压器不限台数。
        /// 无分组的工程全部规则退化通过。校验通过返回 null。
        /// </summary>
        private static TopologyValidationResult? ValidateEmuGroupBindings(
            TopologyProject project, HashSet<string> emuIds, List<string> details)
        {
            var groups = project.Nodes.Where(n => n.TemplateId == "emu_group").ToList();
            var groupIds = groups.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var groupEmuId = groups.ToDictionary(
                n => n.Id,
                n => TopologyParamHelper.GetString(n.Parameters, "emuId"),
                StringComparer.Ordinal);

            var bound = project.Nodes
                .Where(n => n.TemplateId is "pcs" or "ac_breaker" or "transformer"
                    or "split_transformer")
                .Where(n => !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "groupId")))
                .ToList();
            if (bound.Count == 0)
                return null;

            var orphan = bound
                .Where(n => !groupIds.Contains(TopologyParamHelper.GetString(n.Parameters, "groupId")))
                .ToList();
            if (orphan.Count > 0)
            {
                details.Add($"以下设备选择了不存在的所属 EMU 分组：{string.Join("、", orphan.Select(n => n.Label))}");
                return Fail("GROUP_UNASSIGNED", "设备选择的所属 EMU 分组须为工程内存在的 EMU 分组",
                    details: details, problemNodeIds: orphan.Select(n => n.Id).ToList());
            }

            var mismatch = bound.Where(n =>
            {
                string gid = TopologyParamHelper.GetString(n.Parameters, "groupId");
                string devEmu = TopologyParamHelper.GetString(n.Parameters, "emuId");
                return !groupEmuId.TryGetValue(gid, out string? gEmu) ||
                       string.IsNullOrWhiteSpace(gEmu) ||
                       !emuIds.Contains(gEmu) ||
                       !string.Equals(gEmu, devEmu, StringComparison.Ordinal);
            }).ToList();
            if (mismatch.Count > 0)
            {
                details.Add($"以下设备所属 EMU 分组与其所属 EMU 储能单元不一致（或分组未选择有效 EMU）：{string.Join("、", mismatch.Select(n => n.Label))}");
                return Fail("GROUP_EMU_MISMATCH", "EMU 分组所属的 EMU 储能单元须有效且与设备所属 EMU 一致",
                    details: details, problemNodeIds: mismatch.Select(n => n.Id).ToList());
            }

            var groupLabel = groups.ToDictionary(n => n.Id, n => n.Label, StringComparer.Ordinal);
            // 组级断路器至多 1 台；组级电表允许多台（运行期按绑定顺序逐台建镜像）
            var dupGroups = bound
                .Where(n => n.TemplateId == "ac_breaker")
                .GroupBy(n => TopologyParamHelper.GetString(n.Parameters, "groupId"))
                .Where(g => g.Count() > 1)
                .ToList();
            if (dupGroups.Count > 0)
            {
                foreach (var g in dupGroups)
                {
                    var name = groupLabel.TryGetValue(g.Key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : g.Key;
                    details.Add($"EMU 分组「{name}」绑定了 {g.Count()} 台断路器：{string.Join("、", g.Select(n => n.Label))}");
                }
                return Fail("EMU_GROUP_BREAKER_DUPLICATE", "每个 EMU 分组至多绑定 1 台断路器",
                    details: details, problemNodeIds: dupGroups.SelectMany(g => g.Select(n => n.Id)).ToList());
            }

            return null;
        }
    }
}
