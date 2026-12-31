using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Web.Topology
{
    public static partial class TopologyValidator
    {
        /// <summary>
        /// 单台 35 kV 柴发的接线规则：工程至多一台、参数合法，三相只能选择一种完整接法：
        /// 1) 同相接第一段站用 BUS_35；2) 对应相直连 35 kV STS A 路；3) 对应相直连 35 kV STS B 路。
        /// 直连 A 是独立建压电源，必须开启“允许失电转孤岛”（即允许机组自行建压）；
        /// 直连 B 映射 BUS_35，接站用母线也映射 BUS_35；所有接法都校验 35 kV 电压等级和额定频率。
        /// </summary>
        internal static TopologyValidationResult? ValidateDieselGeneratorNodes(TopologyProject project)
        {
            var nodes = project.Nodes
                .Where(n => n.TemplateId == TopologyTemplates.DieselGeneratorId)
                .ToList();
            if (nodes.Count > 1)
            {
                return Fail(
                    "DIESEL_DUPLICATE",
                    "首版只支持一台柴发机组",
                    details: nodes.Select(n => n.Label).ToList(),
                    problemNodeIds: nodes.Select(n => n.Id).ToList());
            }
            if (nodes.Count == 0)
                return null;

            var node = nodes[0];
            var config = TopologyRuntimeConverter.BuildDieselGeneratorConfig(project, node);
            try
            {
                _ = new EssSimulator.EssDeviceSimModel.Devices.DieselGeneratorDevice("dg1", config);
            }
            catch (ArgumentException ex)
            {
                return Fail(
                    "DIESEL_CONFIG_INVALID",
                    $"柴发「{node.Label}」参数无效：{ex.Message}",
                    problemNodeIds: new List<string> { node.Id });
            }

            var mapping = TopologyElectricalMapper.Map(project);
            var phasePorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "ac_a", "ac_b", "ac_c" };
            var connectedPhasePorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var connectedBusIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in project.Edges)
            {
                string? port = null;
                string? otherId = null;
                if (edge.FromNodeId == node.Id)
                {
                    port = edge.FromPortId;
                    otherId = edge.ToNodeId;
                }
                else if (edge.ToNodeId == node.Id)
                {
                    port = edge.ToPortId;
                    otherId = edge.FromNodeId;
                }
                else
                {
                    continue;
                }

                if (port == null || !phasePorts.Contains(port))
                    continue;
                var other = FindNode(project, otherId);
                if (other?.TemplateId != "ac_bus")
                    continue;
                connectedPhasePorts.Add(port);
                connectedBusIds.Add(other.Id);
            }

            if (connectedPhasePorts.Count == 0)
            {
                foreach (var breaker in TopologyStsConnections.DirectNeighbors(project, node.Id)
                             .Where(n => n.TemplateId == "ac_breaker"
                                 && TopologyStsConnections.IsClosedAcBreaker(n)))
                {
                    if (!TopologyStsConnections.TryResolveBreakerGroupTarget(
                            project, node.Id, new[] { "ac_a", "ac_b", "ac_c" }, breaker,
                            out var switchedBus, out _, out _)
                        || switchedBus?.TemplateId != "ac_bus")
                        continue;
                    connectedPhasePorts.UnionWith(new[] { "ac_a", "ac_b", "ac_c" });
                    connectedBusIds.Add(switchedBus.Id);
                    break;
                }
            }

            bool allPhases = connectedPhasePorts.Count == 3;
            bool sameBus = connectedBusIds.Count == 1;
            bool station35 = sameBus
                && mapping.BusRuntimeIds.TryGetValue(connectedBusIds.First(), out var runtimeBus)
                && runtimeBus == EssSimulator.EssDeviceSimModel.Model.RuntimeBusIds.Station35;
            bool busMode = allPhases && sameBus && station35;
            var directInput = TopologyStsConnections.FindDirectStsInput(project, node);
            var directSts = directInput?.Sts;
            var directProfile = directSts != null
                && StsVoltageProfileCatalog.TryGet(
                    TopologyParamHelper.GetString(directSts.Parameters, "voltageProfileId"),
                    out var resolvedProfile)
                ? resolvedProfile : null;
            bool directVoltage35k = Math.Abs(config.AcNominalLineVoltageV - 35000) <= 1.0;
            bool directStsMode = directProfile != null
                && string.Equals(directProfile.Id, StsVoltageProfileCatalog.Mv35kId, StringComparison.OrdinalIgnoreCase)
                && directVoltage35k;

            if (directInput != null
                && (directProfile == null
                    || !string.Equals(directProfile.Id, StsVoltageProfileCatalog.Mv35kId, StringComparison.OrdinalIgnoreCase)))
            {
                return Fail(
                    "DIESEL_STS_PROFILE_UNSUPPORTED",
                    $"柴发「{node.Label}」直连的 STS 必须选择 mv-35k / 35 kV 中压档案；当前档案为 " +
                    $"「{TopologyParamHelper.GetString(directSts!.Parameters, "voltageProfileId")}」",
                    problemNodeIds: new List<string> { node.Id, directSts.Id });
            }

            // 直连 STS A/B 的电压/频率错误应归因为设备与连接点不匹配，而不是笼统地报“没接 BUS35”。
            if (directSts != null && directProfile != null && !directVoltage35k)
            {
                return Fail(
                    "DIESEL_BUS_MISMATCH",
                    $"柴发「{node.Label}」额定线电压 {config.AcNominalLineVoltageV:0.##} V 与其直连的 35 kV STS 输入不匹配",
                    problemNodeIds: new List<string> { node.Id });
            }

            if (directInput is { Source: StsSourceId.A } && !config.EnableIslandMode)
            {
                return Fail(
                    "DIESEL_DIRECT_A_ISLAND_MODE_REQUIRED",
                    $"柴发「{node.Label}」直连 STS A 路时是独立电源，必须开启「允许失电转孤岛」以允许机组自行建立 35 kV 电压；" +
                    "只做并网跟网运行时才会关闭该参数",
                    problemNodeIds: new List<string> { node.Id });
            }

            // 部分接线/接到非 35 kV 站用段的场景保持原有 BUS35_ONLY 诊断；已完整接到后续站用分段时明确指出未支持边界。
            if (!busMode && !directStsMode
                && allPhases && sameBus
                && mapping.BusRuntimeIds.TryGetValue(connectedBusIds.First(), out var otherRuntime)
                && RuntimeBusIds.TryParseStationSection(otherRuntime, out int sectionIndex)
                && sectionIndex > 0)
            {
                return Fail(
                    "DIESEL_SECTION_UNSUPPORTED",
                    $"柴发「{node.Label}」当前只支持第一段站用母线 BUS_35；多主变分段下的 {otherRuntime} 尚未纳入柴发建压/孤岛范围",
                    problemNodeIds: new List<string> { node.Id });
            }

            if (!busMode && !directStsMode)
            {
                return Fail(
                    "DIESEL_BUS35_ONLY",
                    $"柴发「{node.Label}」的 A/B/C 三相必须接到同一台 35 kV 站用母线（BUS_35），" +
                    "或按相直连一台 35 kV STS 的 A/B 输入端子（a_in_a/b/c 或 b_in_a/b/c）",
                    problemNodeIds: new List<string> { node.Id });
            }

            // 运行时柴油机模型固定为 35 kV 设备；不能用母线 nominalVoltage 为 0 或后续通用回放漏掉这一约束。
            if (!directVoltage35k)
            {
                var voltageProblems = new List<string> { node.Id };
                if (sameBus) voltageProblems.Add(connectedBusIds.First());
                return Fail(
                    "DIESEL_BUS_MISMATCH",
                    $"柴发「{node.Label}」额定线电压 {config.AcNominalLineVoltageV:0.##} V，当前组态校验只支持 35 kV 并网柴发",
                    problemNodeIds: voltageProblems);
            }
            if (busMode)
            {
                var busNode = FindNode(project, connectedBusIds.First());
                double busNominal = BusNominalVoltage(busNode);
                if (busNominal > 1 && Math.Abs(busNominal - config.AcNominalLineVoltageV) > 1.0)
                {
                    return Fail(
                        "DIESEL_BUS_MISMATCH",
                        $"柴发「{node.Label}」额定线电压 {config.AcNominalLineVoltageV:0.##} V 与母线「{busNode?.Label}」额定电压 {busNominal:0.##} V 不匹配",
                        problemNodeIds: new List<string> { node.Id, connectedBusIds.First() });
                }
            }

            double targetFrequencyHz;
            if (busMode)
            {
                var grid = project.Nodes.FirstOrDefault(n => n.TemplateId == "grid");
                targetFrequencyHz = grid == null
                    ? 50
                    : TopologyParamHelper.GetDouble(grid.Parameters, "frequencyHz", 50);
                if (!double.IsFinite(targetFrequencyHz) || targetFrequencyHz <= 0)
                    targetFrequencyHz = 50;
            }
            else
            {
                targetFrequencyHz = directProfile!.NominalFrequencyHz;
            }
            double frequencyToleranceHz = Math.Max(0, config.SyncFrequencyToleranceHz);
            bool directFrequencyWindow = directProfile == null
                || (config.FrequencyNominalHz >= directProfile.QualifyFrequencyMinHz
                    && config.FrequencyNominalHz <= directProfile.QualifyFrequencyMaxHz);
            if (!double.IsFinite(config.FrequencyNominalHz)
                || Math.Abs(config.FrequencyNominalHz - targetFrequencyHz) > frequencyToleranceHz + 1e-9
                || !directFrequencyWindow)
            {
                return Fail(
                    "DIESEL_FREQUENCY_MISMATCH",
                    $"柴发「{node.Label}」额定频率 {config.FrequencyNominalHz:0.###} Hz 与其并网电源目标 {targetFrequencyHz:0.###} Hz " +
                    $"不匹配（允许同期频差 {frequencyToleranceHz:0.###} Hz）",
                    problemNodeIds: new List<string> { node.Id });
            }

            return null;
        }

        internal static List<TopologyNode> OrderedStsNodes(TopologyProject project) =>
            project.Nodes
                .Where(n => string.Equals(n.TemplateId, TopologyTemplates.StsId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Y)
                .ThenBy(n => n.X)
                .ThenBy(n => n.Id, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// STS 不通过普通连线端口接入（没有输出母线模型），而是以显式运行时母线 Id 绑定 A/B 分区。
        /// 校验只允许当前径向求解实际存在的同档母线，防止把 220 kV 或未映射的图元名当成 35/690 V 电源。
        /// </summary>
        internal static TopologyValidationResult? ValidateStsNodes(TopologyProject project)
        {
            var nodes = OrderedStsNodes(project);
            if (nodes.Count == 0)
                return null;

            var mapping = TopologyElectricalMapper.Map(project);
            var runtimeBusNominals = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (topologyNodeId, runtimeBusId) in mapping.BusRuntimeIds)
            {
                var busNode = project.Nodes.FirstOrDefault(n => n.Id == topologyNodeId);
                double nominal = BusNominalVoltage(busNode);
                if (nominal > 0 && !runtimeBusNominals.ContainsKey(runtimeBusId))
                    runtimeBusNominals[runtimeBusId] = nominal;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var problem = new List<string> { node.Id };
                bool portWired = TopologyStsConnections.UsesPortConnections(project, node);
                if (portWired)
                {
                    var portError = TopologyStsConnections.Resolve(project, node, out _);
                    if (portError != null)
                    {
                        return Fail(portError.Code,
                            $"STS「{node.Label}」端口接线无效：{portError.Message}", problemNodeIds: problem);
                    }
                }
                var cfg = portWired
                    ? TopologyRuntimeConverter.BuildStsBranchConfig(project, node, i + 1)
                    : TopologyRuntimeConverter.BuildStsBranchConfig(node, i + 1);

                if (!StsVoltageProfileCatalog.TryGet(cfg.Device.VoltageProfileId, out var profile))
                {
                    return Fail("STS_VOLTAGE_PROFILE",
                        $"STS「{node.Label}」电压档案无效：{cfg.Device.VoltageProfileId}", problemNodeIds: problem);
                }

                try
                {
                    _ = new StsDevice(cfg.Id, cfg.Device, profile);
                }
                catch (ArgumentException ex)
                {
                    return Fail("STS_CONFIG_INVALID",
                        $"STS「{node.Label}」参数无效：{ex.Message}", problemNodeIds: problem);
                }

                if (!double.IsFinite(cfg.ProtectedLoadActivePowerKw) || cfg.ProtectedLoadActivePowerKw < 0
                    || !double.IsFinite(cfg.ProtectedLoadReactivePowerKvar))
                {
                    return Fail("STS_LOAD_INVALID",
                        $"STS「{node.Label}」受保护负载有功必须为非负有限值，无功必须为有限值", problemNodeIds: problem);
                }

                // 端口接线模式已由 TopologyStsConnections 从实际边解析 A/B 运行时母线及负载；
                // 属性表中的 sourceABusId/sourceBBusId/protectedLoad* 仅用于旧的无端口工程。
                if (portWired)
                    continue;

                string sourceA = RuntimeBusIds.Canonicalize(cfg.SourceABusId);
                string sourceB = RuntimeBusIds.Canonicalize(cfg.SourceBBusId);
                if (string.IsNullOrWhiteSpace(sourceA) || string.IsNullOrWhiteSpace(sourceB))
                {
                    return Fail("STS_SOURCE_MISSING",
                        $"STS「{node.Label}」必须同时选择 A/B 两路电源母线", problemNodeIds: problem);
                }
                if (string.Equals(sourceA, sourceB, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("STS_SOURCE_SAME",
                        $"STS「{node.Label}」A/B 输入不能是同一路母线", problemNodeIds: problem);
                }

                var aVoltage = ResolveStsSourceVoltage(sourceA, allowMainsEquivalent: true, runtimeBusNominals);
                if (aVoltage == null)
                {
                    return Fail("STS_SOURCE_A_UNSUPPORTED",
                        $"STS「{node.Label}」A 路「{sourceA}」没有映射到当前径向网络的可判定额定电压母线（或市电等值点）", problemNodeIds: problem);
                }
                var bVoltage = ResolveStsSourceVoltage(sourceB, allowMainsEquivalent: false, runtimeBusNominals);
                if (bVoltage == null)
                {
                    return Fail("STS_SOURCE_B_UNSUPPORTED",
                        $"STS「{node.Label}」B 路「{sourceB}」必须引用当前径向网络已有且额定电压可判定的实际母线，不能使用市电等值点", problemNodeIds: problem);
                }
                if (Math.Abs(aVoltage.Value - profile.NominalLineVoltageV) > 1.0
                    || Math.Abs(bVoltage.Value - profile.NominalLineVoltageV) > 1.0)
                {
                    return Fail("STS_SOURCE_VOLTAGE_MISMATCH",
                        $"STS「{node.Label}」的 {profile.DisplayName} 档案须用于 {profile.NominalLineVoltageV:0} V 母线；A={sourceA}/{aVoltage.Value:0} V，B={sourceB}/{bVoltage.Value:0} V", problemNodeIds: problem);
                }
            }

            return null;
        }

        private static double? ResolveStsSourceVoltage(
            string runtimeBusId,
            bool allowMainsEquivalent,
            IReadOnlyDictionary<string, double> runtimeBusNominals)
        {
            if (string.Equals(runtimeBusId, RuntimeBusIds.Station35Mains, StringComparison.Ordinal))
            {
                if (!allowMainsEquivalent || !runtimeBusNominals.TryGetValue(RuntimeBusIds.Station35, out var mainsVoltage))
                    return null;
                return mainsVoltage;
            }

            return runtimeBusNominals.TryGetValue(runtimeBusId, out var nominal) ? nominal : null;
        }

        private static double BusNominalVoltage(TopologyNode? busNode)
        {
            if (busNode == null)
                return 0;
            double nominal = TopologyParamHelper.GetDouble(busNode.Parameters, "nominalVoltage", 0);
            return double.IsFinite(nominal) && nominal > 0 ? nominal : 0;
        }
    }
}
