using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Web.Topology
{
    /// <summary>
    /// 组态校验：编辑连线只做结构完整性；电气连接规则在保存时从上到下回放，遇到第一处问题即中断。
    /// </summary>
    public static class TopologyValidator
    {
        private const double VoltageMatchTolerancePu = 0.02; // 2%

        /// <summary>编辑连线：只检查端点/端口存在、禁止自连与重复边，不套用电气连接规则。</summary>
        public static TopologyValidationResult TryConnect(TopologyProject project, TopologyEdge newEdge) =>
            TryAttachEdge(project, newEdge, enforceElectricalRules: false);

        /// <summary>保存回放用：结构 + 电气连接规则（相位、母线上下侧、电压匹配等）。</summary>
        public static TopologyValidationResult ValidateConnectionRules(TopologyProject project, TopologyEdge newEdge) =>
            TryAttachEdge(project, newEdge, enforceElectricalRules: true);

        private static TopologyValidationResult TryAttachEdge(
            TopologyProject project, TopologyEdge newEdge, bool enforceElectricalRules)
        {
            if (project == null) return Fail("PROJECT_NULL", "工程为空");
            if (newEdge == null) return Fail("EDGE_NULL", "连线为空");

            newEdge.Id = string.IsNullOrWhiteSpace(newEdge.Id) ? Guid.NewGuid().ToString("N") : newEdge.Id;

            var fromNode = FindNode(project, newEdge.FromNodeId);
            var toNode = FindNode(project, newEdge.ToNodeId);
            if (fromNode == null || toNode == null)
            {
                var missing = fromNode == null ? newEdge.FromNodeId : newEdge.ToNodeId;
                return Fail("NODE_MISSING", $"连线端点设备不存在（节点 {missing}），请删除指向它的残留连线", newEdge.Id);
            }
            if (fromNode.Id == toNode.Id)
                return Fail("SELF_LINK", "不能将设备连接到自身", newEdge.Id);

            var fromTpl = TopologyTemplates.Get(fromNode.TemplateId);
            var toTpl = TopologyTemplates.Get(toNode.TemplateId);
            if (fromTpl == null || toTpl == null)
                return Fail("TEMPLATE_MISSING", "未知设备模板", newEdge.Id);

            var fromPort = fromTpl.Ports.FirstOrDefault(p => p.Id == newEdge.FromPortId);
            var toPort = toTpl.Ports.FirstOrDefault(p => p.Id == newEdge.ToPortId);
            if (fromPort == null || toPort == null)
                return Fail("PORT_MISSING", "拐角（端口）不存在", newEdge.Id);

            if (IsDuplicateEdge(project, newEdge))
                return Fail("DUP_EDGE", "相同端口之间已存在连接", newEdge.Id);

            if (!enforceElectricalRules)
                return new TopologyValidationResult { Ok = true, Message = "连接成功" };

            // 母线拐角可挂多台设备；普通设备端口仍独占
            if (PortBusyExclusive(project, fromNode, newEdge.FromPortId) ||
                PortBusyExclusive(project, toNode, newEdge.ToPortId))
                return Fail("PORT_BUSY", "端口已被占用，请先断开原有连接", newEdge.Id);

            if (!TopologyPortContracts.TryValidateAdjacentPorts(
                    fromPort, toPort, out var portCode, out var portMessage))
                return Fail(portCode, portMessage, newEdge.Id);

            // 变压器自身参数：上大下小
            foreach (var n in new[] { fromNode, toNode })
            {
                if (TopologyTemplates.IsTransformerLike(n.TemplateId))
                {
                    double pri = TopologyParamHelper.GetDouble(n.Parameters, "primaryVoltage", 0);
                    double sec = TopologyParamHelper.GetDouble(n.Parameters, "secondaryVoltage", 0);
                    if (pri <= sec)
                        return Fail("XFMR_RATIO", $"变压器「{n.Label}」必须上大下小（一次电压 > 二次电压）", newEdge.Id);
                }
            }

            // AC 母线规则：上侧独占电压源，下侧可挂多台负荷设备
            var busSide = ResolveAcBusSide(fromNode, fromTpl, fromPort, toNode, toTpl, toPort);
            if (busSide != null)
            {
                var busResult = ValidateAcBusConnection(project, busSide.Value.bus, busSide.Value.busTpl,
                    busSide.Value.busPort, busSide.Value.other, busSide.Value.otherTpl, busSide.Value.otherPort, newEdge);
                if (!busResult.Ok) return busResult;
            }

            // 电表：统一 PT/CT 三相口须接同一 AC 母线，相位正确，且 PT 一次电压匹配
            var meterResult = ValidateMeterConnection(project, fromNode, fromTpl, fromPort, toNode, toTpl, toPort, newEdge);
            if (!meterResult.Ok) return meterResult;

            // 变压器 ↔ 母线电压匹配（母线已带电或已有额定）
            var xfmrResult = ValidateTransformerBusVoltage(fromNode, fromTpl, fromPort, toNode, toTpl, toPort, newEdge);
            if (!xfmrResult.Ok) return xfmrResult;

            var splitEarResult = ValidateSplitTransformerEarBuses(
                project, fromNode, fromPort, toNode, toPort, newEdge);
            if (!splitEarResult.Ok) return splitEarResult;

            // PCS / 光伏单元 AC 侧电压与母线匹配
            var emuResult = ValidateEmuBusVoltage(fromNode, fromTpl, fromPort, toNode, toTpl, toPort, newEdge);
            if (!emuResult.Ok) return emuResult;

            var svgVoltage = ValidateSvgBusVoltage(fromNode, fromPort, toNode, toPort, newEdge);
            if (!svgVoltage.Ok) return svgVoltage;

            // DC：单线 dc 只能接到 dc_pos（约定正极）或另一 dc；禁止接到 dc_neg
            var dcResult = ValidateDcPolarity(fromPort, toPort, newEdge);
            if (!dcResult.Ok) return dcResult;

            return new TopologyValidationResult { Ok = true, Message = "连接成功" };
        }

        /// <summary>应用成功连接：写入边，并刷新 AC 母线带电状态。</summary>
        public static TopologyProject ApplyConnect(TopologyProject project, TopologyEdge edge)
        {
            project.Edges.Add(edge);
            RefreshAcBusEnergization(project);
            project.UpdatedAtUtc = DateTime.UtcNow;
            return project;
        }

        public static TopologyProject RemoveEdge(TopologyProject project, string edgeId)
        {
            project.Edges.RemoveAll(e => e.Id == edgeId);
            RefreshAcBusEnergization(project);
            project.UpdatedAtUtc = DateTime.UtcNow;
            return project;
        }

        public static void RefreshAcBusEnergization(TopologyProject project)
        {
            var buses = project.Nodes.Where(n => n.TemplateId == "ac_bus").ToList();
            var states = TopologyStatePropagation.EvaluateAc(project);
            foreach (var bus in buses)
            {
                var tpl = TopologyTemplates.Get(bus.TemplateId);
                TopologyAcTerminalState? supply = null;
                if (tpl != null)
                {
                    foreach (var port in tpl.Ports)
                    {
                        if (port.Kind != "ac_phase" || string.IsNullOrEmpty(port.Phase)) continue;
                        if (states.TryGetValue((bus.Id, port.Id), out var state) && state.Energized)
                        {
                            supply = state;
                            break;
                        }
                    }
                }

                bool was = IsTruthy(bus.Parameters, "energized");
                double oldV = TopologyParamHelper.GetDouble(bus.Parameters, "nominalVoltage", 0);
                string? oldSrc = bus.Parameters.TryGetValue("sourceNodeId", out var raw)
                    ? raw?.ToString()
                    : null;
                if (supply == null)
                {
                    bus.Parameters["energized"] = false;
                    bus.Parameters["sourceNodeId"] = null;
                    continue;
                }

                if (!was || Math.Abs(oldV - supply.VoltageV) > 0.01 || oldSrc != supply.SourceNodeId)
                {
                    bus.Parameters["energized"] = true;
                    bus.Parameters["sourceNodeId"] = supply.SourceNodeId;
                    bus.Parameters["nominalVoltage"] = supply.VoltageV;
                }
            }
        }

        private static TopologyValidationResult ValidateAcBusConnection(
            TopologyProject project,
            TopologyNode bus,
            TopologyTemplate busTpl,
            TopologyPortDef busPort,
            TopologyNode other,
            TopologyTemplate otherTpl,
            TopologyPortDef otherPort,
            TopologyEdge newEdge)
        {
            // 仅端口级标记计为电压源（避免变压器一次侧被误判为第二电源）
            bool otherIsSource = otherPort.IsVoltageSourcePort;
            bool otherIsBreaker = other.TemplateId == "ac_breaker";
            bool busTop = string.Equals(busPort.Side, "top", StringComparison.OrdinalIgnoreCase);
            // STS 的受保护输出可向专用保护母线上侧供电；该母线只能带下游 load，
            // 由 ValidateStsNodes 的受保护母线规则完整校验，不能当作普通站用母线使用。
            bool otherIsStsOutput = other.TemplateId == TopologyTemplates.StsId
                && TopologyStsConnections.OutputPortIds.Contains(otherPort.Id, StringComparer.Ordinal);
            if (busTop && otherIsStsOutput)
                return Ok();

            var existingSources = FindVoltageSourcesOnBus(project, bus.Id);

            // 上侧：电压源，或串联三相断路器（其后可接电压源）
            if (busTop)
            {
                if (!otherIsSource && !otherIsBreaker)
                {
                    string topHint = other.TemplateId == TopologyTemplates.DieselGeneratorId
                        ? "柴发机组按注入式发电支路建模，请接到母线的非电源侧（下侧 A'/B'/C'）三相端子；上侧仅保留给电网、主变进线或三相断路器"
                        : $"母线「{bus.Label}」上侧拐角只能连接电压源（电网，或变压器二次侧）或三相断路器，不能接入「{other.Label}」。负荷设备请接到下侧拐角。";
                    return Fail(
                        "BUS_TOP_SOURCE_ONLY",
                        topHint,
                        newEdge.Id);
                }

                // 断路器对侧已有电压源时，按该源做多源/电压校验
                var incomingSources = otherIsBreaker
                    ? FindVoltageSourcesBehindBreaker(project, other, otherPort.Id)
                    : new List<(string sourceNodeId, double voltage)> { (other.Id, PortVoltage(other, otherPort)) };

                foreach (var src in incomingSources)
                {
                    if (existingSources.Count > 0 &&
                        existingSources.All(s => s.sourceNodeId != src.sourceNodeId))
                    {
                        return Fail(
                            "BUS_MULTI_SOURCE",
                            $"母线「{bus.Label}」已接入电压源「{LabelOf(project, existingSources[0].sourceNodeId)}」，" +
                            $"禁止再接入「{LabelOf(project, src.sourceNodeId)}」。已拒绝本次连接。",
                            newEdge.Id,
                            new List<string>
                            {
                                $"既有电压源节点: {existingSources[0].sourceNodeId}",
                                $"冲突电压源节点: {src.sourceNodeId}"
                            });
                    }

                    double busV = TopologyParamHelper.GetDouble(bus.Parameters, "nominalVoltage", 0);
                    bool energized = IsTruthy(bus.Parameters, "energized") || existingSources.Count > 0;
                    if (energized && busV > 1 && src.voltage > 1 && !VoltageMatches(busV, src.voltage))
                    {
                        return Fail(
                            "BUS_VOLTAGE_MISMATCH",
                            $"电压源「{LabelOf(project, src.sourceNodeId)}」输出 {src.voltage:0.##} V，与母线「{bus.Label}」电压 {busV:0.##} V 不匹配",
                            newEdge.Id);
                    }
                }

                return Ok();
            }

            // 下侧：挂载负荷/测量设备/串联断路器，允许多台；电压源应接上侧
            if (otherIsSource)
            {
                return Fail(
                    "BUS_BOTTOM_LOAD_ONLY",
                    $"母线「{bus.Label}」下侧拐角用于挂载设备，电压源「{other.Label}」请接到上侧拐角。",
                    newEdge.Id);
            }

            return Ok();
        }

        private static TopologyValidationResult ValidateMeterConnection(
            TopologyProject project,
            TopologyNode a, TopologyTemplate aTpl, TopologyPortDef aPort,
            TopologyNode b, TopologyTemplate bTpl, TopologyPortDef bPort,
            TopologyEdge newEdge)
        {
            TopologyNode? meter = null;
            TopologyPortDef? meterPort = null;
            TopologyNode? other = null;
            TopologyPortDef? otherPort = null;

            if (a.TemplateId == "ac_meter") { meter = a; meterPort = aPort; other = b; otherPort = bPort; }
            else if (b.TemplateId == "ac_meter") { meter = b; meterPort = bPort; other = a; otherPort = aPort; }
            else return Ok();

            if (other!.TemplateId != "ac_bus")
                return Fail("METER_NOT_BUS",
                    $"电表「{meter!.Label}」的 {meterPort!.Label}（PT/CT 统一口）必须连接到三相母线，不能接到「{other.Label}」",
                    newEdge.Id);

            if (otherPort!.Phase != meterPort!.Phase)
                return Fail("METER_PHASE",
                    $"电表端口 {meterPort.Label}（{meterPort.Phase} 相）与母线端口 {otherPort.Label}（{otherPort.Phase} 相）相位不一致",
                    newEdge.Id);

            // 统一抽头：该口同时承载 PT/CT，校验 PT 一次与母线电压
            double ptV = TopologyParamHelper.GetDouble(meter.Parameters, "ptPrimaryVoltage", 0);
            double busV = ResolveBusVoltage(project, other);
            if (busV > 1 && !VoltageMatches(busV, ptV))
                return Fail("METER_PT_MISMATCH",
                    $"电表 PT 一次 {ptV:0.##} V 与母线「{other.Label}」电压 {busV:0.##} V 不匹配（PT/CT 共用端口）",
                    newEdge.Id);

            // 三相统一口须接到同一母线
            var meterEdges = project.Edges.Where(e => e.FromNodeId == meter.Id || e.ToNodeId == meter.Id).ToList();
            foreach (var e in meterEdges)
            {
                var otherId = e.FromNodeId == meter.Id ? e.ToNodeId : e.FromNodeId;
                if (otherId != other.Id && project.Nodes.Any(n => n.Id == otherId && n.TemplateId == "ac_bus"))
                    return Fail("METER_MULTI_BUS", $"电表「{meter.Label}」的 PT/CT 三相口必须全部接到同一母线", newEdge.Id);
            }

            return Ok();
        }

        private static TopologyValidationResult ValidateTransformerBusVoltage(
            TopologyNode a, TopologyTemplate aTpl, TopologyPortDef aPort,
            TopologyNode b, TopologyTemplate bTpl, TopologyPortDef bPort,
            TopologyEdge newEdge)
        {
            TopologyNode? xfmr = null; TopologyPortDef? xfmrPort = null;
            TopologyNode? bus = null;

            if (TopologyTemplates.IsTransformerLike(a.TemplateId) && b.TemplateId == "ac_bus")
            { xfmr = a; xfmrPort = aPort; bus = b; }
            else if (TopologyTemplates.IsTransformerLike(b.TemplateId) && a.TemplateId == "ac_bus")
            { xfmr = b; xfmrPort = bPort; bus = a; }
            else return Ok();

            double termV = PortVoltage(xfmr!, xfmrPort!);
            double busV = TopologyParamHelper.GetDouble(bus!.Parameters, "nominalVoltage", 0);
            bool energized = IsTruthy(bus.Parameters, "energized");

            if (energized && busV > 1 && !VoltageMatches(busV, termV))
            {
                return Fail(
                    "XFMR_BUS_MISMATCH",
                    $"变压器「{xfmr!.Label}」{xfmrPort!.Label} 侧 {termV:0.##} V 与母线「{bus.Label}」{busV:0.##} V 不匹配，已拒绝连接",
                    newEdge.Id);
            }

            // 母线未带电但用户预填了额定电压
            if (!energized && busV > 1 && !VoltageMatches(busV, termV))
            {
                return Fail(
                    "XFMR_BUS_MISMATCH",
                    $"变压器「{xfmr!.Label}」{xfmrPort!.Label} 侧 {termV:0.##} V 与母线预设 {busV:0.##} V 不匹配",
                    newEdge.Id);
            }

            return Ok();
        }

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

        /// <summary>全站一台 SVG，额定容量须大于 0。通过时返回 null。</summary>
        internal static TopologyValidationResult? ValidateSvgNodes(TopologyProject project)
        {
            var nodes = project.Nodes.Where(n => n.TemplateId == "svg").ToList();
            if (nodes.Count > 1)
            {
                return Fail(
                    "SVG_DUPLICATE",
                    "全站只能有一台 SVG",
                    details: nodes.Select(n => n.Label).ToList(),
                    problemNodeIds: nodes.Select(n => n.Id).ToList());
            }

            if (nodes.Count == 1)
            {
                double rated = TopologyParamHelper.GetDouble(nodes[0].Parameters, "ratedCapacityKvar", 0);
                if (rated <= 0)
                {
                    return Fail(
                        "SVG_RATED",
                        $"SVG「{nodes[0].Label}」额定容量须大于 0 kvar",
                        problemNodeIds: new List<string> { nodes[0].Id });
                }
            }

            return null;
        }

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

        private static TopologyValidationResult ValidateSvgBusVoltage(
            TopologyNode a, TopologyPortDef aPort,
            TopologyNode b, TopologyPortDef bPort,
            TopologyEdge newEdge)
        {
            TopologyNode? svg = null;
            TopologyPortDef? svgPort = null;
            TopologyNode? bus = null;
            if (a.TemplateId == "svg" && b.TemplateId == "ac_bus")
            { svg = a; svgPort = aPort; bus = b; }
            else if (b.TemplateId == "svg" && a.TemplateId == "ac_bus")
            { svg = b; svgPort = bPort; bus = a; }
            else return Ok();

            if (!svgPort!.Kind.StartsWith("ac")) return Ok();

            double svgV = TopologyParamHelper.GetDouble(svg!.Parameters, "acVoltage", 0);
            double busV = TopologyParamHelper.GetDouble(bus!.Parameters, "nominalVoltage", 0);
            if (busV > 1 && !VoltageMatches(busV, svgV))
            {
                return Fail(
                    "SVG_BUS_MISMATCH",
                    $"SVG「{svg.Label}」交流侧 {svgV:0.##} V 与母线「{bus.Label}」{busV:0.##} V 不匹配",
                    newEdge.Id);
            }

            return Ok();
        }

        private static TopologyValidationResult ValidateDcPolarity(
            TopologyPortDef a, TopologyPortDef b, TopologyEdge newEdge)
        {
            bool aDc = IsDc(a.Kind);
            bool bDc = IsDc(b.Kind);
            if (!aDc || !bDc) return Ok();

            // 统一为正/负双拐角：同极性相接，禁止正负对短
            string pa = NormalizeDcPolarity(a.Kind);
            string pb = NormalizeDcPolarity(b.Kind);
            if (pa != pb)
            {
                return Fail(
                    "DC_POLARITY",
                    $"直流极性不匹配：{a.Label}({PolarityLabel(pa)}) ↔ {b.Label}({PolarityLabel(pb)})。正极只能接正极，负极只能接负极。",
                    newEdge.Id);
            }

            return Ok();
        }

        private static string NormalizeDcPolarity(string kind) => kind switch
        {
            "dc_pos" => "pos",
            "dc_neg" => "neg",
            // 兼容旧工程里残留的无极性 dc，按正极处理
            "dc" => "pos",
            _ => kind
        };

        private static string PolarityLabel(string p) => p == "neg" ? "负极" : "正极";

        private static (TopologyNode bus, TopologyTemplate busTpl, TopologyPortDef busPort, TopologyNode other, TopologyTemplate otherTpl, TopologyPortDef otherPort)?
            ResolveAcBusSide(
                TopologyNode a, TopologyTemplate aTpl, TopologyPortDef aPort,
                TopologyNode b, TopologyTemplate bTpl, TopologyPortDef bPort)
        {
            if (a.TemplateId == "ac_bus" && aPort.Kind == "ac_phase")
                return (a, aTpl, aPort, b, bTpl, bPort);
            if (b.TemplateId == "ac_bus" && bPort.Kind == "ac_phase")
                return (b, bTpl, bPort, a, aTpl, aPort);
            return null;
        }

        private static List<(string sourceNodeId, double voltage)> FindVoltageSourcesOnBus(
            TopologyProject project, string busId)
        {
            var list = new List<(string, double)>();
            var visited = new HashSet<string>(StringComparer.Ordinal) { busId };
            foreach (var e in project.Edges)
            {
                string? otherId = null;
                string? otherPortId = null;
                if (e.FromNodeId == busId) { otherId = e.ToNodeId; otherPortId = e.ToPortId; }
                else if (e.ToNodeId == busId) { otherId = e.FromNodeId; otherPortId = e.FromPortId; }
                else continue;

                var other = FindNode(project, otherId);
                if (other == null) continue;
                var tpl = TopologyTemplates.Get(other.TemplateId);
                var port = tpl?.Ports.FirstOrDefault(p => p.Id == otherPortId);
                if (port == null) continue;

                if (other.TemplateId == "ac_breaker")
                {
                    list.AddRange(CollectLiveThroughBreaker(project, other, otherPortId!, visited));
                    continue;
                }

                if (other.TemplateId == "ac_bus")
                {
                    list.AddRange(LiveFromEnergizedBus(other));
                    continue;
                }

                if (!port.IsVoltageSourcePort) continue;
                list.Add((other.Id, PortVoltage(other, port)));
            }

            return list
                .GroupBy(x => x.Item1)
                .Select(g => g.First())
                .ToList();
        }

        /// <summary>经断路器对侧查找带电上一级（合闸时）：电压源、已带电母线，或再经合闸断路器穿越。</summary>
        private static List<(string sourceNodeId, double voltage)> FindVoltageSourcesBehindBreaker(
            TopologyProject project, TopologyNode breaker, string portFacingBus) =>
            CollectLiveThroughBreaker(project, breaker, portFacingBus, new HashSet<string>(StringComparer.Ordinal));

        private static List<(string sourceNodeId, double voltage)> CollectLiveThroughBreaker(
            TopologyProject project, TopologyNode breaker, string portFacingBus, HashSet<string> visited)
        {
            var list = new List<(string, double)>();
            if (!IsBreakerClosed(breaker)) return list;
            if (!visited.Add(breaker.Id)) return list;

            string? opposite = OppositeBreakerPort(portFacingBus);
            if (opposite == null) return list;

            foreach (var e in project.Edges)
            {
                string? otherId = null;
                string? otherPortId = null;
                if (e.FromNodeId == breaker.Id && e.FromPortId == opposite)
                { otherId = e.ToNodeId; otherPortId = e.ToPortId; }
                else if (e.ToNodeId == breaker.Id && e.ToPortId == opposite)
                { otherId = e.FromNodeId; otherPortId = e.FromPortId; }
                else continue;

                var other = FindNode(project, otherId);
                if (other == null || otherPortId == null) continue;
                list.AddRange(CollectLiveAt(project, other, otherPortId, visited));
            }

            return list
                .GroupBy(x => x.Item1)
                .Select(g => g.First())
                .ToList();
        }

        private static List<(string sourceNodeId, double voltage)> CollectLiveAt(
            TopologyProject project, TopologyNode node, string portId, HashSet<string> visited)
        {
            if (node.TemplateId == "ac_breaker")
                return CollectLiveThroughBreaker(project, node, portId, visited);

            if (node.TemplateId == "ac_bus")
                return LiveFromEnergizedBus(node);

            var tpl = TopologyTemplates.Get(node.TemplateId);
            var port = tpl?.Ports.FirstOrDefault(p => p.Id == portId);
            if (port == null || !port.IsVoltageSourcePort)
                return new List<(string, double)>();
            return new List<(string, double)> { (node.Id, PortVoltage(node, port)) };
        }

        private static List<(string sourceNodeId, double voltage)> LiveFromEnergizedBus(TopologyNode bus)
        {
            var list = new List<(string, double)>();
            if (!IsTruthy(bus.Parameters, "energized")) return list;
            double v = TopologyParamHelper.GetDouble(bus.Parameters, "nominalVoltage", 0);
            if (v > 1)
                list.Add((BusSourceId(bus), v));
            return list;
        }

        private static string BusSourceId(TopologyNode bus)
        {
            if (bus.Parameters.TryGetValue("sourceNodeId", out var raw) && raw != null)
            {
                var s = raw.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            return bus.Id;
        }

        private static string? OppositeBreakerPort(string portId) => portId switch
        {
            "a" => "a2",
            "b" => "b2",
            "c" => "c2",
            "a2" => "a",
            "b2" => "b",
            "c2" => "c",
            _ => null
        };

        private static bool IsBreakerClosed(TopologyNode breaker)
        {
            if (!breaker.Parameters.TryGetValue("closed", out var v) || v == null) return true;
            if (v is bool b) return b;
            if (v is System.Text.Json.JsonElement je)
            {
                if (je.ValueKind == System.Text.Json.JsonValueKind.True) return true;
                if (je.ValueKind == System.Text.Json.JsonValueKind.False) return false;
                if (je.ValueKind == System.Text.Json.JsonValueKind.String &&
                    bool.TryParse(je.GetString(), out var pb)) return pb;
            }
            if (bool.TryParse(v.ToString(), out var parsed)) return parsed;
            return true;
        }

        private static double ResolveBusVoltage(TopologyProject project, TopologyNode bus)
        {
            var sources = FindVoltageSourcesOnBus(project, bus.Id);
            if (sources.Count > 0) return sources[0].voltage;
            return TopologyParamHelper.GetDouble(bus.Parameters, "nominalVoltage", 0);
        }

        private static double PortVoltage(TopologyNode node, TopologyPortDef port)
        {
            if (!string.IsNullOrEmpty(port.VoltageParam))
                return TopologyParamHelper.GetDouble(node.Parameters, port.VoltageParam!, 0);
            return 0;
        }

        private static bool VoltageMatches(double a, double b)
        {
            if (a <= 0 || b <= 0) return false;
            double mid = (a + b) / 2.0;
            return Math.Abs(a - b) / mid <= VoltageMatchTolerancePu;
        }

        /// <summary>
        /// 直流母线全部端口、三相母线下侧端口允许一对多；
        /// 三相母线上侧与普通设备端口独占。
        /// </summary>
        private static bool AllowsMultiConnect(TopologyNode node, string portId)
        {
            if (node.TemplateId == "dc_bus")
                return true;
            if (node.TemplateId == "ac_bus")
            {
                var port = TopologyTemplates.Get(node.TemplateId)?.Ports.FirstOrDefault(p => p.Id == portId);
                return string.Equals(port?.Side, "bottom", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        private static bool PortBusyExclusive(TopologyProject project, TopologyNode node, string portId)
        {
            if (AllowsMultiConnect(node, portId))
                return false;
            return project.Edges.Any(e =>
                (e.FromNodeId == node.Id && e.FromPortId == portId) ||
                (e.ToNodeId == node.Id && e.ToPortId == portId));
        }

        private static bool IsDuplicateEdge(TopologyProject project, TopologyEdge edge) =>
            project.Edges.Any(e =>
                (e.FromNodeId == edge.FromNodeId && e.FromPortId == edge.FromPortId &&
                 e.ToNodeId == edge.ToNodeId && e.ToPortId == edge.ToPortId) ||
                (e.FromNodeId == edge.ToNodeId && e.FromPortId == edge.ToPortId &&
                 e.ToNodeId == edge.FromNodeId && e.ToPortId == edge.FromPortId));

        /// <summary>
        /// 将单条连线扩展为同组端口：交流同侧 A/B/C，或直流同侧正/负。
        /// 非成组端口则原样返回一条。
        /// </summary>
        public static List<TopologyEdge> ExpandBundle(TopologyProject project, TopologyEdge seed)
        {
            if (project == null || seed == null) return new List<TopologyEdge>();

            var fromNode = FindNode(project, seed.FromNodeId);
            var toNode = FindNode(project, seed.ToNodeId);
            if (fromNode == null || toNode == null)
                return new List<TopologyEdge> { CloneEdge(seed) };

            var fromTpl = TopologyTemplates.Get(fromNode.TemplateId);
            var toTpl = TopologyTemplates.Get(toNode.TemplateId);
            if (fromTpl == null || toTpl == null)
                return new List<TopologyEdge> { CloneEdge(seed) };

            var fromPort = fromTpl.Ports.FirstOrDefault(p => p.Id == seed.FromPortId);
            var toPort = toTpl.Ports.FirstOrDefault(p => p.Id == seed.ToPortId);
            if (fromPort == null || toPort == null)
                return new List<TopologyEdge> { CloneEdge(seed) };

            // 交流三相：按相位配对，限定在所选侧及成组键（双耳左右耳虽同在下侧，须各自成组）
            if (fromPort.Kind == "ac_phase" && toPort.Kind == "ac_phase" &&
                !string.IsNullOrEmpty(fromPort.Phase) && !string.IsNullOrEmpty(toPort.Phase))
            {
                var fromGroup = fromTpl.Ports.Where(p => SameAcPhaseBundle(fromPort, p)).ToList();
                var toByPhase = toTpl.Ports
                    .Where(p => SameAcPhaseBundle(toPort, p))
                    .GroupBy(p => p.Phase!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                if (fromGroup.Count >= 2 && toByPhase.Count >= 2)
                {
                    var list = new List<TopologyEdge>();
                    foreach (var fp in fromGroup.OrderBy(p => PhaseOrder(p.Phase)))
                    {
                        if (!toByPhase.TryGetValue(fp.Phase!, out var tp)) continue;
                        list.Add(new TopologyEdge
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            FromNodeId = seed.FromNodeId,
                            FromPortId = fp.Id,
                            ToNodeId = seed.ToNodeId,
                            ToPortId = tp.Id
                        });
                    }
                    if (list.Count > 0) return list;
                }
            }

            // 直流正负：同侧成对
            if (IsDc(fromPort.Kind) && IsDc(toPort.Kind))
            {
                var fromPair = FindDcPair(fromTpl, fromPort);
                var toPair = FindDcPair(toTpl, toPort);
                if (fromPair != null && toPair != null)
                {
                    return new List<TopologyEdge>
                    {
                        new()
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            FromNodeId = seed.FromNodeId,
                            FromPortId = fromPair.Value.pos.Id,
                            ToNodeId = seed.ToNodeId,
                            ToPortId = toPair.Value.pos.Id
                        },
                        new()
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            FromNodeId = seed.FromNodeId,
                            FromPortId = fromPair.Value.neg.Id,
                            ToNodeId = seed.ToNodeId,
                            ToPortId = toPair.Value.neg.Id
                        }
                    };
                }
            }

            return new List<TopologyEdge> { CloneEdge(seed) };
        }

        /// <summary>
        /// 成组连接（编辑）：先 ExpandBundle，再逐条写入；不做电气规则校验。
        /// 任一条结构失败则整组回滚（不修改入参 project）。
        /// </summary>
        public static TopologyValidationResult TryConnectBundle(
            TopologyProject project,
            TopologyEdge seed,
            out TopologyProject? updated)
        {
            updated = null;
            if (project == null || seed == null)
                return Fail("BAD_REQUEST", "工程或连线为空");

            var bundle = ExpandBundle(project, seed);
            if (bundle.Count == 0)
                return Fail("BUNDLE_EMPTY", "无法生成连线");

            var work = CloneProject(project);
            var applied = 0;
            foreach (var edge in bundle)
            {
                if (IsDuplicateEdge(work, edge))
                    continue;

                var validation = TryConnect(work, edge);
                if (!validation.Ok)
                {
                    validation.ProblemNodeIds = new List<string> { seed.FromNodeId, seed.ToNodeId }
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                    return validation;
                }

                ApplyConnect(work, edge);
                applied++;
            }

            updated = work;
            return new TopologyValidationResult
            {
                Ok = true,
                Message = applied == 0 ? "连接已存在" : $"已连接 {applied} 条",
                Details = { $"成组端口 {bundle.Count}，新建 {applied}" }
            };
        }

        /// <summary>
        /// 保存工程：先查电网/主断，再按画布从上到下回放连线套用电气规则，遇到第一处问题即中断。
        /// 电表为只读测量设备：不要求/不允许用户绑定到并网点或 EMU 分组，任何数量均合法。
        /// </summary>
        public static TopologyValidationResult ValidateProjectForSave(TopologyProject project)
        {
            if (project == null)
                return Fail("PROJECT_NULL", "工程为空");

            var details = new List<string>();
            var grids = project.Nodes.Where(n => n.TemplateId == "grid").ToList();
            if (grids.Count == 0)
            {
                details.Add("缺少电网模型");
                return Fail("NEED_GRID", "工程须包含至少一个电网模型",
                    details: details,
                    problemNodeIds: project.Nodes.Select(n => n.Id).ToList());
            }

            var mainBreakers = project.Nodes
                .Where(n => n.TemplateId == "ac_breaker" && TopologyParamHelper.GetBool(n.Parameters, "isMainBreaker"))
                .ToList();
            if (mainBreakers.Count == 0)
            {
                var breakers = project.Nodes.Where(n => n.TemplateId == "ac_breaker").Select(n => n.Id).ToList();
                details.Add("未指定主断路器（请在三相断路器属性中勾选「作为主断路器」）");
                return Fail("NEED_MAIN_BREAKER", "须指定有且仅有一个主断路器",
                    details: details, problemNodeIds: breakers);
            }
            if (mainBreakers.Count > 1)
            {
                details.Add($"当前主断路器：{string.Join("、", mainBreakers.Select(n => n.Label))}");
                return Fail("MULTI_MAIN_BREAKER", "主断路器有且只能有一个",
                    details: details, problemNodeIds: mainBreakers.Select(n => n.Id).ToList());
            }

            var dieselCheck = ValidateDieselGeneratorNodes(project);
            if (dieselCheck != null)
                return dieselCheck;

            var stsCheck = ValidateStsNodes(project);
            if (stsCheck != null)
                return stsCheck;

            // PCS 归属：每台 PCS 的 emuId 须指向工程内存在的 EMU 虚拟节点
            var emuIds = project.Nodes.Where(n => n.TemplateId == "emu").Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var protectedOutputAssets = TopologyStsOutputAssets.Collect(project);
            var orphanPcs = project.Nodes
                .Where(n => n.TemplateId == "pcs")
                .Where(n => !protectedOutputAssets.PcsIds.Contains(n.Id))
                .Where(n => !emuIds.Contains(TopologyParamHelper.GetString(n.Parameters, "emuId")))
                .ToList();
            if (orphanPcs.Count > 0)
            {
                details.Add($"以下 PCS 未选择有效的所属 EMU 储能单元：{string.Join("、", orphanPcs.Select(n => n.Label))}");
                return Fail("PCS_EMU_UNASSIGNED", "每条 PCS 变流器支路须在参数中选择所属 EMU 储能单元",
                    details: details, problemNodeIds: orphanPcs.Select(n => n.Id).ToList());
            }

            // 断路器/电表/变压器归属（可选）：已选 emuId 时须指向存在的 EMU，且每个 EMU 至多各 1 台
            var emuBindingCheck = ValidateEmuDeviceBindings(project, emuIds, details);
            if (emuBindingCheck != null)
                return emuBindingCheck;

            var splitBindingCheck = ValidateSplitTransformerBindings(project, emuIds, details);
            if (splitBindingCheck != null)
                return splitBindingCheck;

            var splitOverlapCheck = ValidateSplitTransformerPcsOverlap(project, details);
            if (splitOverlapCheck != null)
                return splitOverlapCheck;

            // EMU 分组归属（可选）：已选 groupId 时须指向存在的分组，且分组与设备所属 EMU 一致；组级断路器至多 1 台（电表允许多台）
            var groupBindingCheck = ValidateEmuGroupBindings(project, emuIds, details);
            if (groupBindingCheck != null)
                return groupBindingCheck;

            // 至少一个含 PCS 的 EMU，或旧光伏单元，或含支路的光伏单元
            var emusWithPcs = project.Nodes
                .Where(n => n.TemplateId == "emu")
                .Where(e => project.Nodes.Any(p =>
                    p.TemplateId == "pcs" &&
                    !protectedOutputAssets.PcsIds.Contains(p.Id) &&
                    TopologyParamHelper.GetString(p.Parameters, "emuId") == e.Id))
                .ToList();
            var pvUnits = project.Nodes.Where(n => n.TemplateId == "pv_unit" && !protectedOutputAssets.PvUnitIds.Contains(n.Id)).ToList();
            var branchCheck = ValidatePvBranches(project, details, protectedOutputAssets.PvPcsIds);
            if (branchCheck != null)
                return branchCheck;
            var moduleCheck = ValidatePvModuleModels(project, details);
            if (moduleCheck != null)
                return moduleCheck;
            var pvuWithPcs = ListPvBranches(project, protectedOutputAssets.PvPcsIds);
            if (emusWithPcs.Count == 0 && pvUnits.Count == 0 && pvuWithPcs.Count == 0 && !protectedOutputAssets.HasAny)
            {
                details.Add("工程中至少需要一个含 PCS 的 EMU 储能单元或光伏单元");
                return Fail("NO_GENERATION_UNIT", "工程中至少需要一个含 PCS 的 EMU 储能单元或光伏单元",
                    details: details, problemNodeIds: project.Nodes.Select(n => n.Id).ToList());
            }

            var svgCheck = ValidateSvgNodes(project);
            if (svgCheck != null)
                return svgCheck;

            var work = CloneProject(project);
            work.Edges.Clear();
            RefreshAcBusEnergization(work);

            foreach (var edge in OrderEdgesTopToBottom(project))
            {
                var replay = CloneEdge(edge);
                replay.Id = string.IsNullOrWhiteSpace(edge.Id) ? replay.Id : edge.Id;
                var rule = ValidateConnectionRules(work, replay);
                if (!rule.Ok)
                {
                    if (rule.Details.Count == 0)
                        rule.Details.Add(rule.Message);
                    if (rule.ProblemNodeIds.Count == 0)
                    {
                        rule.ProblemNodeIds = new List<string> { edge.FromNodeId, edge.ToNodeId }
                            .Distinct(StringComparer.Ordinal)
                            .ToList();
                    }
                    return rule;
                }

                ApplyConnect(work, replay);
            }

            return new TopologyValidationResult
            {
                Ok = true,
                Message = "工程配置校验通过",
                Details =
                {
                    $"电网：{grids[0].Label}",
                    $"主断路器：{mainBreakers[0].Label}",
                    $"三相电表：共 {project.Nodes.Count(n => n.TemplateId == "ac_meter")} 块（只读测量，无需绑定）"
                }
            };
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

        private static IEnumerable<TopologyEdge> OrderEdgesTopToBottom(TopologyProject project)
        {
            double YOf(string id) => FindNode(project, id)?.Y ?? 0;
            double XOf(string id) => FindNode(project, id)?.X ?? 0;
            return project.Edges
                .OrderBy(e => Math.Min(YOf(e.FromNodeId), YOf(e.ToNodeId)))
                .ThenBy(e => Math.Min(XOf(e.FromNodeId), XOf(e.ToNodeId)))
                .ThenBy(e => e.FromNodeId, StringComparer.Ordinal)
                .ThenBy(e => e.FromPortId, StringComparer.Ordinal)
                .ThenBy(e => e.ToNodeId, StringComparer.Ordinal)
                .ThenBy(e => e.ToPortId, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal);
        }

        /// <summary>同侧且同一成组键的交流相口才参与快捷连线（双耳左右耳互不展开）。</summary>
        private static bool SameAcPhaseBundle(TopologyPortDef seed, TopologyPortDef candidate) =>
            candidate.Kind == "ac_phase"
            && !string.IsNullOrEmpty(candidate.Phase)
            && string.Equals(candidate.Side, seed.Side, StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                TopologyTemplates.AcPhaseBundleKey(candidate.Id),
                TopologyTemplates.AcPhaseBundleKey(seed.Id),
                StringComparison.OrdinalIgnoreCase);

        private static int PhaseOrder(string? phase) => phase?.ToUpperInvariant() switch
        {
            "A" => 0,
            "B" => 1,
            "C" => 2,
            _ => 9
        };

        private static (TopologyPortDef pos, TopologyPortDef neg)? FindDcPair(TopologyTemplate tpl, TopologyPortDef seed)
        {
            var sidePorts = tpl.Ports
                .Where(p => IsDc(p.Kind) &&
                            string.Equals(p.Side, seed.Side, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var pos = sidePorts.FirstOrDefault(p => p.Kind is "dc_pos" or "dc");
            var neg = sidePorts.FirstOrDefault(p => p.Kind == "dc_neg");
            if (pos == null || neg == null) return null;
            return (pos, neg);
        }

        private static TopologyEdge CloneEdge(TopologyEdge e) => new()
        {
            Id = string.IsNullOrWhiteSpace(e.Id) ? Guid.NewGuid().ToString("N") : e.Id,
            FromNodeId = e.FromNodeId,
            FromPortId = e.FromPortId,
            ToNodeId = e.ToNodeId,
            ToPortId = e.ToPortId
        };

        internal static TopologyProject CloneProject(TopologyProject project)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(project);
            return System.Text.Json.JsonSerializer.Deserialize<TopologyProject>(json)
                   ?? new TopologyProject();
        }

        internal readonly record struct PvBranchGroup(
            TopologyNode Unit,
            IReadOnlyList<TopologyNode> Branches,
            IReadOnlyList<TopologyNode> Arrays);

        /// <summary>
        /// 光伏单元端口次序：先比编号，编号空缺的排在后面；编号相同或都空缺时按节点从上到下、从左到右。
        /// </summary>
        internal static int ComparePvu(TopologyNode a, TopologyNode b)
        {
            int rankA = PvuRank(a);
            int rankB = PvuRank(b);
            int byRank = rankA.CompareTo(rankB);
            if (byRank != 0)
                return byRank;
            int byY = a.Y.CompareTo(b.Y);
            if (byY != 0)
                return byY;
            int byX = a.X.CompareTo(b.X);
            if (byX != 0)
                return byX;
            return string.CompareOrdinal(a.Id, b.Id);
        }

        private static readonly IComparer<TopologyNode> PvuOrder = Comparer<TopologyNode>.Create(ComparePvu);

        /// <summary>编号从 1 起。缺省、0 和非正数视为未编号，排到已编号单元之后。</summary>
        private static int PvuRank(TopologyNode node)
        {
            double raw = TopologyParamHelper.GetDouble(node.Parameters, "unitNumber", 0);
            if (raw < 1)
                return int.MaxValue;
            return (int)Math.Round(raw);
        }

        /// <summary>含至少一条光伏 PCS 支路的光伏单元。次序见 <see cref="ComparePvu"/>，支路按 Y/X。</summary>
        internal static List<PvBranchGroup> ListPvBranches(
            TopologyProject project, IReadOnlySet<string>? excludeBranchIds = null)
        {
            var groups = new List<PvBranchGroup>();
            foreach (var unit in project.Nodes.Where(n => n.TemplateId == "pvu").OrderBy(n => n, PvuOrder))
            {
                var branches = project.Nodes
                    .Where(n => n.TemplateId == "pv_pcs"
                        && !(excludeBranchIds != null && excludeBranchIds.Contains(n.Id))
                        && TopologyParamHelper.GetString(n.Parameters, "pvuId") == unit.Id)
                    .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id)
                    .ToList();
                if (branches.Count == 0)
                    continue;
                var arrays = branches
                    .Select(b => DirectNeighbors(project, b.Id).FirstOrDefault(n => n.TemplateId == "pv_array"))
                    .Where(n => n != null)
                    .Cast<TopologyNode>()
                    .ToList();
                groups.Add(new PvBranchGroup(unit, branches, arrays));
            }
            return groups;
        }

        internal static List<TopologyNode> DirectNeighbors(TopologyProject project, string nodeId)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in project.Edges)
            {
                if (e.FromNodeId == nodeId) ids.Add(e.ToNodeId);
                else if (e.ToNodeId == nodeId) ids.Add(e.FromNodeId);
            }
            return project.Nodes.Where(n => ids.Contains(n.Id)).ToList();
        }

        /// <summary>
        /// 光伏 PCS 必须归入 pvu，直流口直连恰好一个方阵。
        /// 同一单元内组件型号、串数和额定功率必须一致。
        /// </summary>
        internal static TopologyValidationResult? ValidatePvBranches(
            TopologyProject project, List<string> details, IReadOnlySet<string>? protectedPvPcsIds = null)
        {
            var pvuIds = project.Nodes.Where(n => n.TemplateId == "pvu").Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var branches = project.Nodes.Where(n => n.TemplateId == "pv_pcs").ToList();
            var unassigned = branches
                .Where(n => !(protectedPvPcsIds != null && protectedPvPcsIds.Contains(n.Id)))
                .Where(n => !pvuIds.Contains(TopologyParamHelper.GetString(n.Parameters, "pvuId")))
                .ToList();
            if (unassigned.Count > 0)
            {
                details.Add($"以下光伏 PCS 未选择有效的所属光伏单元：{string.Join("、", unassigned.Select(n => n.Label))}");
                return Fail("PV_PCS_UNASSIGNED", "每条光伏 PCS 支路须在参数中选择所属光伏单元",
                    details: details, problemNodeIds: unassigned.Select(n => n.Id).ToList());
            }

            var viaBus = new List<TopologyNode>();
            var unpaired = new List<TopologyNode>();
            foreach (var branch in branches)
            {
                var neighbors = DirectNeighbors(project, branch.Id);
                if (neighbors.Any(n => n.TemplateId == "dc_bus"))
                    viaBus.Add(branch);
                else if (neighbors.Count(n => n.TemplateId == "pv_array") != 1)
                    unpaired.Add(branch);
            }
            if (viaBus.Count > 0)
            {
                details.Add($"以下光伏 PCS 经过直流母线：{string.Join("、", viaBus.Select(n => n.Label))}");
                return Fail("PV_PCS_DC_BUS", "光伏 PCS 的直流口须直连光伏方阵，不能经过直流母线",
                    details: details, problemNodeIds: viaBus.Select(n => n.Id).ToList());
            }
            if (unpaired.Count > 0)
            {
                details.Add($"以下光伏 PCS 没有恰好一个方阵：{string.Join("、", unpaired.Select(n => n.Label))}");
                return Fail("PV_PCS_ARRAY", "每条光伏 PCS 支路的直流口须直连恰好一个光伏方阵",
                    details: details, problemNodeIds: unpaired.Select(n => n.Id).ToList());
            }

            var shared = project.Nodes
                .Where(n => n.TemplateId == "pv_array")
                .Where(n => DirectNeighbors(project, n.Id).Count(b => b.TemplateId == "pv_pcs") > 1)
                .ToList();
            if (shared.Count > 0)
            {
                details.Add($"以下方阵连接了多条光伏 PCS：{string.Join("、", shared.Select(n => n.Label))}");
                return Fail("PV_ARRAY_SHARED", "每个光伏方阵只能直连一条光伏 PCS 支路",
                    details: details, problemNodeIds: shared.Select(n => n.Id).ToList());
            }

            foreach (var group in ListPvBranches(project, protectedPvPcsIds))
            {
                var models = group.Arrays
                    .Select(a => TopologyParamHelper.GetString(a.Parameters, "moduleModel"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var strings = group.Arrays
                    .Select(a => (int)TopologyParamHelper.GetDouble(a.Parameters, "stringCount", 16))
                    .Distinct()
                    .ToList();
                var modules = group.Arrays
                    .Select(a => (int)TopologyParamHelper.GetDouble(a.Parameters, "modulesPerString", 30))
                    .Distinct()
                    .ToList();
                var rated = group.Branches
                    .Select(b => TopologyParamHelper.GetDouble(b.Parameters, "pcsRatedPowerKw", 320))
                    .Distinct()
                    .ToList();
                if (models.Count > 1 || strings.Count > 1 || modules.Count > 1 || rated.Count > 1)
                {
                    details.Add($"光伏单元「{group.Unit.Label}」内支路的组件型号、串数或额定功率不一致");
                    var ids = group.Branches.Select(b => b.Id).Concat(group.Arrays.Select(a => a.Id)).ToList();
                    return Fail("PV_BRANCH_MISMATCH", "同一光伏单元内的组件型号、串数和 PCS 额定功率必须一致",
                        details: details, problemNodeIds: ids);
                }

                var unknown = group.Arrays.Where(a =>
                {
                    var model = TopologyParamHelper.GetString(a.Parameters, "moduleModel");
                    return !string.IsNullOrWhiteSpace(model)
                        && !EssDeviceSimModel.Pv.TrinaPvModuleCatalog.TryGet(model, out _);
                }).ToList();
                if (unknown.Count > 0)
                {
                    var known = string.Join("、", EssDeviceSimModel.Pv.TrinaPvModuleCatalog.KnownModels);
                    foreach (var n in unknown)
                        details.Add($"{n.Label}：{TopologyParamHelper.GetString(n.Parameters, "moduleModel")}");
                    return Fail("PV_UNKNOWN_MODULE", $"未知光伏组件型号。已知型号：{known}",
                        details: details, problemNodeIds: unknown.Select(n => n.Id).ToList());
                }
            }

            // 校验受保护网络直连 pv_pcs 所连方阵的组件型号
            if (protectedPvPcsIds is { Count: > 0 })
            {
                var protectedArrays = branches
                    .Where(b => protectedPvPcsIds.Contains(b.Id))
                    .SelectMany(b => DirectNeighbors(project, b.Id).Where(n => n.TemplateId == "pv_array"))
                    .Where(a =>
                    {
                        var model = TopologyParamHelper.GetString(a.Parameters, "moduleModel");
                        return !string.IsNullOrWhiteSpace(model)
                            && !EssDeviceSimModel.Pv.TrinaPvModuleCatalog.TryGet(model, out _);
                    })
                    .ToList();
                if (protectedArrays.Count > 0)
                {
                    var known = string.Join("、", EssDeviceSimModel.Pv.TrinaPvModuleCatalog.KnownModels);
                    foreach (var n in protectedArrays)
                        details.Add($"{n.Label}：{TopologyParamHelper.GetString(n.Parameters, "moduleModel")}");
                    return Fail("PV_UNKNOWN_MODULE", $"未知光伏组件型号。已知型号：{known}",
                        details: details, problemNodeIds: protectedArrays.Select(n => n.Id).ToList());
                }
            }

            return ValidatePvTransformers(project, pvuIds, details, protectedPvPcsIds);
        }

        /// <summary>归入指定光伏单元的普通变压器，按 Y/X 排序。</summary>
        internal static List<TopologyNode> TransformersOfPvu(TopologyProject project, string pvuId) =>
            project.Nodes
                .Where(n => n.TemplateId == "transformer"
                    && string.Equals(TopologyParamHelper.GetString(n.Parameters, "pvuId"), pvuId, StringComparison.Ordinal))
                .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id)
                .ToList();

        /// <summary>
        /// 光伏箱变是画布上的变压器：与 EMU 归属互斥，每个含支路的光伏单元恰好一台。
        /// 变压器二次电压须与该单元光伏 PCS 的交流侧一致。
        /// </summary>
        private static TopologyValidationResult? ValidatePvTransformers(
            TopologyProject project, HashSet<string> pvuIds, List<string> details,
            IReadOnlySet<string>? protectedPvPcsIds = null)
        {
            var bound = project.Nodes
                .Where(n => n.TemplateId == "transformer")
                .Where(n => !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "pvuId")))
                .ToList();

            var both = bound
                .Where(n => !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "emuId")))
                .ToList();
            if (both.Count > 0)
            {
                details.Add($"以下变压器同时选择了储能单元和光伏单元：{string.Join("、", both.Select(n => n.Label))}");
                return Fail("PV_XFMR_BOTH", "变压器的所属 EMU 与所属光伏单元只能选一个",
                    details: details, problemNodeIds: both.Select(n => n.Id).ToList());
            }

            var orphan = bound
                .Where(n => !pvuIds.Contains(TopologyParamHelper.GetString(n.Parameters, "pvuId")))
                .ToList();
            if (orphan.Count > 0)
            {
                details.Add($"以下变压器选择了不存在的所属光伏单元：{string.Join("、", orphan.Select(n => n.Label))}");
                return Fail("PV_XFMR_UNASSIGNED", "变压器的所属光伏单元须为工程内存在的光伏单元",
                    details: details, problemNodeIds: orphan.Select(n => n.Id).ToList());
            }

            var dupGroups = bound
                .GroupBy(n => TopologyParamHelper.GetString(n.Parameters, "pvuId"), StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .ToList();
            if (dupGroups.Count > 0)
            {
                var labels = project.Nodes.Where(n => n.TemplateId == "pvu").ToDictionary(n => n.Id, n => n.Label);
                foreach (var g in dupGroups)
                {
                    var name = labels.TryGetValue(g.Key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : g.Key;
                    details.Add($"光伏单元「{name}」绑定了 {g.Count()} 台变压器：{string.Join("、", g.Select(n => n.Label))}");
                }
                return Fail("PV_XFMR_DUPLICATE", "每个光伏单元只能绑定一台变压器",
                    details: details, problemNodeIds: dupGroups.SelectMany(g => g.Select(n => n.Id)).ToList());
            }

            foreach (var group in ListPvBranches(project, protectedPvPcsIds))
            {
                var xf = TransformersOfPvu(project, group.Unit.Id);
                if (xf.Count == 0)
                {
                    details.Add($"光伏单元「{group.Unit.Label}」没有绑定变压器");
                    return Fail("PV_XFMR_MISSING", "每个含支路的光伏单元须绑定一台变压器作为箱变",
                        details: details, problemNodeIds: new List<string> { group.Unit.Id });
                }

                double secondary = TopologyParamHelper.GetDouble(xf[0].Parameters, "secondaryVoltage", 0);
                var mismatch = group.Branches
                    .Where(b => !VoltageMatches(secondary, TopologyParamHelper.GetDouble(b.Parameters, "acVoltage", 0)))
                    .ToList();
                if (mismatch.Count > 0)
                {
                    details.Add(
                        $"变压器「{xf[0].Label}」二次 {secondary:0.##} V 与光伏 PCS 交流侧不一致：{string.Join("、", mismatch.Select(n => n.Label))}");
                    return Fail("PV_XFMR_VOLTAGE", "光伏箱变二次电压须与该单元光伏 PCS 的交流侧线电压一致",
                        details: details,
                        problemNodeIds: mismatch.Select(n => n.Id).Append(xf[0].Id).ToList());
                }
            }

            return null;
        }

        private static TopologyValidationResult? ValidatePvModuleModels(TopologyProject project, List<string> details)
        {
            var bad = project.Nodes
                .Where(n => n.TemplateId == "pv_unit")
                .Where(n =>
                {
                    var model = TopologyParamHelper.GetString(n.Parameters, "moduleModel");
                    if (string.IsNullOrWhiteSpace(model))
                        return false;
                    return !EssDeviceSimModel.Pv.TrinaPvModuleCatalog.TryGet(model, out _);
                })
                .ToList();
            if (bad.Count == 0)
                return null;

            var known = string.Join("、", EssDeviceSimModel.Pv.TrinaPvModuleCatalog.KnownModels);
            foreach (var n in bad)
                details.Add($"{n.Label}：{TopologyParamHelper.GetString(n.Parameters, "moduleModel")}");
            return Fail(
                "PV_UNKNOWN_MODULE",
                $"未知光伏组件型号。已知型号：{known}",
                details: details,
                problemNodeIds: bad.Select(n => n.Id).ToList());
        }

        private static TopologyNode? FindNode(TopologyProject p, string id) =>
            p.Nodes.FirstOrDefault(n => n.Id == id);

        private static string LabelOf(TopologyProject p, string id) =>
            FindNode(p, id)?.Label ?? id;

        private static bool IsDc(string kind) =>
            kind is "dc" or "dc_pos" or "dc_neg";

        private static bool IsTruthy(Dictionary<string, object?> parameters, string key)
        {
            if (!parameters.TryGetValue(key, out var raw) || raw == null) return false;
            if (raw is bool b) return b;
            if (raw is System.Text.Json.JsonElement je)
            {
                if (je.ValueKind == System.Text.Json.JsonValueKind.True) return true;
                if (je.ValueKind == System.Text.Json.JsonValueKind.False) return false;
            }
            return string.Equals(raw.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static TopologyValidationResult Ok() => new() { Ok = true, Message = "ok" };

        private static TopologyValidationResult Fail(
            string code,
            string message,
            string? rejectEdgeId = null,
            List<string>? details = null,
            List<string>? problemNodeIds = null) =>
            new()
            {
                Ok = false,
                Code = code,
                Message = message,
                RejectEdgeId = rejectEdgeId,
                Details = details ?? new List<string>(),
                ProblemNodeIds = problemNodeIds ?? new List<string>()
            };
    }
}
