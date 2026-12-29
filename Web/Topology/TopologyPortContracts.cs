namespace EssSimulator.Web.Topology
{
    /// <summary>
    /// 电气端口的供电方向与用途。设备只声明各端口能接受什么、能提供什么；
    /// STS、断路器和母线不再按对端模板 Id 判断整条支路能否连接。
    /// </summary>
    internal enum TopologyPortRole
    {
        None,
        AcBus,
        AcSwitch,
        AcSource,
        AcConverter,
        AcTransformerPrimary,
        AcTransformerSecondary,
        AcLoad,
        AcReactive,
        AcMeter,
        StsInput,
        StsOutput,
        DcBus,
        DcTerminal
    }

    internal readonly record struct TopologyPortContract(
        TopologyPortDef? Definition,
        TopologyPortRole Role,
        bool CanSupply,
        bool CanAcceptSupply,
        bool IsPassThrough,
        bool IsJunction);

    /// <summary>
    /// 端口能力表。这里描述的是设备端口的接口能力（电源出口、受电端、串联开关、
    /// 母线汇合点等），不是“某整机只能接到另一某整机”的关联白名单。
    /// </summary>
    internal static class TopologyPortContracts
    {
        private static readonly string[] AcPhases = { "A", "B", "C" };
        public static TopologyPortContract Describe(TopologyNode node, string portId)
        {
            var tpl = TopologyTemplates.Get(node.TemplateId);
            var def = tpl?.Ports.FirstOrDefault(p =>
                string.Equals(p.Id, portId, StringComparison.OrdinalIgnoreCase));
            if (def == null)
                return new TopologyPortContract(null, TopologyPortRole.None, false, false, false, false);

            if (def.Kind is "dc" || def.Kind.StartsWith("dc_", StringComparison.Ordinal))
            {
                bool dcBus = node.TemplateId == "dc_bus";
                return new TopologyPortContract(
                    def,
                    dcBus ? TopologyPortRole.DcBus : TopologyPortRole.DcTerminal,
                    CanSupply: dcBus,
                    CanAcceptSupply: dcBus,
                    IsPassThrough: false,
                    IsJunction: dcBus);
            }

            if (node.TemplateId == "ac_bus")
                return new TopologyPortContract(def, TopologyPortRole.AcBus, true, true, false, true);
            if (node.TemplateId == "ac_breaker")
                return new TopologyPortContract(def, TopologyPortRole.AcSwitch, true, true, true, false);
            if (node.TemplateId == "grid" || node.TemplateId == "diesel_generator")
                return new TopologyPortContract(def, TopologyPortRole.AcSource, true, false, false, false);
            if (node.TemplateId is "pcs" or "pv_unit" or "pv_pcs")
                return new TopologyPortContract(def, TopologyPortRole.AcConverter, true, true, false, false);
            if (TopologyTemplates.IsTransformerLike(node.TemplateId))
            {
                bool primary = def.Id.StartsWith("pri_", StringComparison.OrdinalIgnoreCase);
                if (def.IsVoltageSourcePort || !primary && (def.Id.StartsWith("sec_", StringComparison.OrdinalIgnoreCase)
                    || def.Id.StartsWith("ear_", StringComparison.OrdinalIgnoreCase)))
                {
                    return new TopologyPortContract(
                        def, TopologyPortRole.AcTransformerSecondary, true, false, false, false);
                }
                if (primary)
                {
                    return new TopologyPortContract(
                        def, TopologyPortRole.AcTransformerPrimary, false, true, false, false);
                }
            }
            if (node.TemplateId == TopologyTemplates.StsId)
            {
                if (def.Id.StartsWith("a_in_", StringComparison.OrdinalIgnoreCase)
                    || def.Id.StartsWith("b_in_", StringComparison.OrdinalIgnoreCase))
                    return new TopologyPortContract(def, TopologyPortRole.StsInput, false, true, false, false);
                if (def.Id.StartsWith("out_", StringComparison.OrdinalIgnoreCase))
                    return new TopologyPortContract(def, TopologyPortRole.StsOutput, true, false, false, false);
            }
            if (node.TemplateId == "load")
                return new TopologyPortContract(def, TopologyPortRole.AcLoad, false, true, false, false);
            if (node.TemplateId == "svg")
                return new TopologyPortContract(def, TopologyPortRole.AcReactive, false, true, false, false);
            if (node.TemplateId == "ac_meter")
                return new TopologyPortContract(def, TopologyPortRole.AcMeter, false, true, false, false);

            if (def.IsVoltageSourcePort)
                return new TopologyPortContract(def, TopologyPortRole.AcSource, true, false, false, false);
            return new TopologyPortContract(def, TopologyPortRole.AcLoad, false, true, false, false);
        }

        /// <summary>该端口能否直接与 STS 某路输入相连；经串联断路器由路径解析继续判断。</summary>
        public static bool CanConnectToStsInput(TopologyNode node, string portId)
        {
            var role = Describe(node, portId).Role;
            return role is TopologyPortRole.AcBus
                or TopologyPortRole.AcSwitch
                or TopologyPortRole.AcSource
                or TopologyPortRole.AcConverter
                or TopologyPortRole.AcTransformerSecondary;
        }

        /// <summary>STS 输出正对的端口能否承接受保护供电；负载、母线、变流器、变压器一次侧或开关可接入。</summary>
        public static bool CanConnectToStsOutput(TopologyNode node, string portId) =>
            Describe(node, portId).Role is TopologyPortRole.AcBus
                or TopologyPortRole.AcSwitch
                or TopologyPortRole.AcLoad
                or TopologyPortRole.AcConverter
                or TopologyPortRole.AcTransformerPrimary;

        /// <summary>经输出总开关后的最终 STS 输出端仍须是受保护网络中的受电设备或母线。</summary>
        public static bool CanTerminateStsOutput(TopologyNode node, string portId) =>
            Describe(node, portId).Role is TopologyPortRole.AcLoad
                or TopologyPortRole.AcBus
                or TopologyPortRole.AcConverter
                or TopologyPortRole.AcTransformerPrimary;

        /// <summary>
        /// 返回某设备所有“向外供电”的三相端口组。端口组按物理相别和绕组/接口分组，
        /// 不按使用方写白名单，因此新增电源设备只需声明端口角色即可被识别。
        /// </summary>
        public static IReadOnlyList<string[]> SupplyPhaseGroups(TopologyNode node)
        {
            var tpl = TopologyTemplates.Get(node.TemplateId);
            if (tpl == null) return Array.Empty<string[]>();
            var groups = new Dictionary<string, List<TopologyPortDef>>(StringComparer.Ordinal);
            foreach (var port in tpl.Ports)
            {
                if (port.Kind != "ac_phase" || string.IsNullOrEmpty(port.Phase)) continue;
                var contract = Describe(node, port.Id);
                bool supplies = contract.Role is TopologyPortRole.AcSource
                    or TopologyPortRole.AcConverter
                    or TopologyPortRole.AcTransformerSecondary;
                if (!supplies) continue;
                string key = SupplyGroupKey(node, port.Id);
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<TopologyPortDef>();
                list.Add(port);
            }

            var result = new List<string[]>();
            foreach (var group in groups.Values)
            {
                if (group.Count < 3) continue;
                var byPhase = group
                    .Where(p => AcPhases.Contains(p.Phase, StringComparer.OrdinalIgnoreCase))
                    .GroupBy(p => p.Phase!.ToUpperInvariant())
                    .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
                if (byPhase.Count != 3) continue;
                result.Add(new[] { byPhase["A"], byPhase["B"], byPhase["C"] });
            }
            return result;
        }

        public static string[]? ThreePhaseSupplyPorts(TopologyNode node) =>
            SupplyPhaseGroups(node).FirstOrDefault();

        public static bool IsThreePhaseSupplyGroup(TopologyNode node, IReadOnlyList<string> portIds) =>
            SupplyPhaseGroups(node).Any(group =>
                group.SequenceEqual(portIds, StringComparer.OrdinalIgnoreCase));

        public static bool IsClosedSeriesAcPass(TopologyNode node) =>
            Describe(node, "a").Role == TopologyPortRole.AcSwitch
            && TopologyParamHelper.GetBool(node.Parameters, "closed", true);

        public static string? NextPassThroughPort(TopologyNode node, string incomingPortId)
        {
            if (Describe(node, incomingPortId).Role != TopologyPortRole.AcSwitch) return null;
            return incomingPortId switch
            {
                "a" => "a2", "b" => "b2", "c" => "c2",
                "a2" => "a", "b2" => "b", "c2" => "c",
                _ => null
            };
        }

        public static bool IsAcSupplyTerminal(TopologyNode node, string portId)
        {
            var contract = Describe(node, portId);
            return contract.CanSupply
                && contract.Role is TopologyPortRole.AcSource
                    or TopologyPortRole.AcConverter
                    or TopologyPortRole.AcTransformerSecondary;
        }

        public static bool IsThreePhaseTerminalPort(string portId) =>
            portId is "sec_a" or "sec_b" or "sec_c"
                or "ac_a" or "ac_b" or "ac_c"
                or "a" or "b" or "c";

        /// <summary>仅检查一对相邻端口的电气接口是否兼容；不查看设备以外的拓扑。</summary>
        public static bool TryValidateAdjacentPorts(
            TopologyPortDef a, TopologyPortDef b, out string code, out string message)
        {
            code = "";
            message = "";
            bool aAc = a.Kind == "ac_phase";
            bool bAc = b.Kind == "ac_phase";
            bool aDc = a.Kind == "dc" || a.Kind.StartsWith("dc_", StringComparison.Ordinal);
            bool bDc = b.Kind == "dc" || b.Kind.StartsWith("dc_", StringComparison.Ordinal);
            if (!(aAc && bAc) && !(aDc && bDc))
            {
                code = "DOMAIN_MISMATCH";
                message = $"端口类型不兼容：{a.Label}({a.Kind}) ↔ {b.Label}({b.Kind})。交流不能接直流。";
                return false;
            }
            if (aAc && bAc && !string.IsNullOrEmpty(a.Phase) && !string.IsNullOrEmpty(b.Phase)
                && !string.Equals(a.Phase, b.Phase, StringComparison.OrdinalIgnoreCase))
            {
                code = "PHASE_MISMATCH";
                message = $"相位不匹配：{a.Label}({a.Phase}) ↔ {b.Label}({b.Phase})";
                return false;
            }
            return true;
        }

        private static string SupplyGroupKey(TopologyNode node, string portId)
        {
            if (node.TemplateId == "split_transformer")
            {
                if (portId.StartsWith("ear_l_", StringComparison.OrdinalIgnoreCase)) return "ear_l";
                if (portId.StartsWith("ear_r_", StringComparison.OrdinalIgnoreCase)) return "ear_r";
            }
            return "";
        }
    }
}
