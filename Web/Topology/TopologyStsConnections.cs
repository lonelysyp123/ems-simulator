using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Web.Topology
{
    internal sealed record StsPortBinding(
        string SourceARuntimeBusId,
        string SourceBRuntimeBusId,
        string SourceANodeId,
        string SourceBNodeId,
        double ProtectedLoadActivePowerKw,
        double ProtectedLoadReactivePowerKvar,
        string LoadNodeId,
        string LoadLabel);

    internal sealed record StsPortConnectionError(string Code, string Message);

    /// <summary>
    /// STS 可连线端口与运行时 A/B 母线、受保护负载之间的适配。
    /// 旧工程没有 STS 端口连线时继续走 sourceABusId/sourceBBusId + protectedLoad* 参数；
    /// 一旦任一 STS 端口连线，则九个端子（A 输入三相、B 输入三相、受保护负载输出三相）必须全部合法接线。
    /// </summary>
    internal static class TopologyStsConnections
    {
        public static readonly string[] SourceAPortIds = { "a_in_a", "a_in_b", "a_in_c" };
        public static readonly string[] SourceBPortIds = { "b_in_a", "b_in_b", "b_in_c" };
        public static readonly string[] OutputPortIds = { "out_a", "out_b", "out_c" };

        private static readonly string[] AllPortIds =
            SourceAPortIds.Concat(SourceBPortIds).Concat(OutputPortIds).ToArray();

        public static bool UsesPortConnections(TopologyProject project, TopologyNode sts) =>
            project.Edges.Any(e => IsStsPortEdge(e, sts.Id));

        public static HashSet<string> FindLoadNodeIds(TopologyProject project)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var protectedBusIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in project.Edges)
            {
                string? outputOwnerId = null;
                string? otherId = null;
                if (OutputPortIds.Contains(edge.FromPortId, StringComparer.Ordinal))
                {
                    outputOwnerId = edge.FromNodeId;
                    otherId = edge.ToNodeId;
                }
                else if (OutputPortIds.Contains(edge.ToPortId, StringComparer.Ordinal))
                {
                    outputOwnerId = edge.ToNodeId;
                    otherId = edge.FromNodeId;
                }
                if (outputOwnerId == null) continue;
                var owner = project.Nodes.FirstOrDefault(n => n.Id == outputOwnerId);
                if (owner?.TemplateId != TopologyTemplates.StsId) continue;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other?.TemplateId == "load")
                    ids.Add(other.Id);
                else if (other?.TemplateId == "ac_bus")
                    protectedBusIds.Add(other.Id);
            }
            // STS 输出接到专用受保护母线时，直接挂在该母线上的 load 同样属于受保护负载。
            foreach (var busId in protectedBusIds)
            {
                foreach (var edge in project.Edges)
                {
                    string? otherId = edge.FromNodeId == busId ? edge.ToNodeId
                        : edge.ToNodeId == busId ? edge.FromNodeId : null;
                    if (otherId == null) continue;
                    var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                    if (other?.TemplateId == "load")
                        ids.Add(other.Id);
                }
            }
            return ids;
        }

        /// <summary>
        /// 柴发 ac_a/ac_b/ac_c 分别直连同一台 STS 的 b_in_a/b_in_b/b_in_c 时返回该 STS；否则返回 null。
        /// 直连仍映射到运行时 BUS_35（B 路孤岛母线），不要求再经过一台物理组态母线。
        /// </summary>
        public static TopologyNode? FindDirectStsBInput(TopologyProject project, TopologyNode diesel)
        {
            var phasePairs = new[]
            {
                (DieselPort: "ac_a", StsPort: "b_in_a"),
                (DieselPort: "ac_b", StsPort: "b_in_b"),
                (DieselPort: "ac_c", StsPort: "b_in_c")
            };
            TopologyNode? target = null;
            foreach (var (dieselPort, stsPort) in phasePairs)
            {
                var matches = new List<TopologyNode>();
                foreach (var edge in project.Edges)
                {
                    string? otherId = null;
                    string? otherPort = null;
                    if (edge.FromNodeId == diesel.Id && edge.FromPortId == dieselPort)
                    {
                        otherId = edge.ToNodeId;
                        otherPort = edge.ToPortId;
                    }
                    else if (edge.ToNodeId == diesel.Id && edge.ToPortId == dieselPort)
                    {
                        otherId = edge.FromNodeId;
                        otherPort = edge.FromPortId;
                    }
                    else
                    {
                        continue;
                    }
                    if (otherPort != stsPort) continue;
                    var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                    if (other?.TemplateId == TopologyTemplates.StsId && matches.All(n => n.Id != other.Id))
                        matches.Add(other);
                }
                if (matches.Count != 1) return null;
                if (target == null) target = matches[0];
                else if (target.Id != matches[0].Id) return null;
            }
            return target;
        }

        public static StsPortConnectionError? Resolve(
            TopologyProject project,
            TopologyNode sts,
            out StsPortBinding? binding)
        {
            binding = null;
            var profileId = TopologyParamHelper.GetString(sts.Parameters, "voltageProfileId", StsVoltageProfileCatalog.Mv35kId);
            if (!StsVoltageProfileCatalog.TryGet(profileId, out var profile))
                return new StsPortConnectionError("STS_VOLTAGE_PROFILE", $"电压档案无效：{profileId}");

            var a = ResolveInputGroup(project, sts, SourceAPortIds, "A", allowDiesel: false, out var aError);
            if (aError != null) return aError;
            var b = ResolveInputGroup(project, sts, SourceBPortIds, "B", allowDiesel: true, out var bError);
            if (bError != null) return bError;

            var mapping = TopologyElectricalMapper.Map(project);
            if (!mapping.BusRuntimeIds.TryGetValue(a!.Id, out var aRaw))
                return new StsPortConnectionError("STS_SOURCE_A_UNSUPPORTED",
                    $"A 路母线「{BusLabel(a)}」未映射到当前径向网络运行时母线");
            string bRaw;
            if (b!.TemplateId == TopologyTemplates.DieselGeneratorId)
            {
                if (profile.Id != StsVoltageProfileCatalog.Mv35kId)
                    return new StsPortConnectionError("STS_SOURCE_B_UNSUPPORTED",
                        $"B 路直连柴发仅适用于 35 kV STS，当前档案为 {profile.DisplayName}");
                bRaw = RuntimeBusIds.Station35;
            }
            else if (!mapping.BusRuntimeIds.TryGetValue(b.Id, out bRaw))
            {
                return new StsPortConnectionError("STS_SOURCE_B_UNSUPPORTED",
                    $"B 路母线「{BusLabel(b)}」未映射到当前径向网络运行时母线");
            }

            // 35 kV 站用母线在物理组态中只有一台；A 路端口接到它时代表市电检测等值侧，
            // 运行时映射为 BUS_35_MAINS；B 路仍是实际 BUS_35。两路都接到站用母线也由端口组区分。
            string aRuntime = profile.Id == StsVoltageProfileCatalog.Mv35kId
                && string.Equals(aRaw, RuntimeBusIds.Station35, StringComparison.Ordinal)
                ? RuntimeBusIds.Station35Mains
                : aRaw;
            string bRuntime = bRaw;

            if (string.Equals(aRuntime, bRuntime, StringComparison.Ordinal))
                return new StsPortConnectionError("STS_SOURCE_SAME", "A/B 两路输入不能是同一路母线");

            double aV = BusNominal(a);
            double bV = b.TemplateId == TopologyTemplates.DieselGeneratorId
                ? TopologyParamHelper.GetDouble(b.Parameters, "acNominalLineVoltageV", 0)
                : BusNominal(b);
            if (Math.Abs(aV - profile.NominalLineVoltageV) > 1.0
                || Math.Abs(bV - profile.NominalLineVoltageV) > 1.0)
                return new StsPortConnectionError("STS_SOURCE_VOLTAGE_MISMATCH",
                    $"STS 的 {profile.DisplayName} 档案须用于 {profile.NominalLineVoltageV:0} V 母线；" +
                    $"A={aRuntime}/{aV:0} V，B={bRuntime}/{bV:0} V");

            var load = ResolveOutputLoad(project, sts, profile, out var protectedP, out var protectedQ, out var loadError);
            if (loadError != null) return loadError;

            binding = new StsPortBinding(
                aRuntime, bRuntime, a.Id, b.Id,
                protectedP, protectedQ, load!.Id, LoadLabel(load));
            return null;
        }

        private static TopologyNode? ResolveInputGroup(
            TopologyProject project,
            TopologyNode sts,
            string[] portIds,
            string sideLabel,
            bool allowDiesel,
            out StsPortConnectionError? error)
        {
            error = null;
            TopologyNode? groupBus = null;
            foreach (var portId in portIds)
            {
                var connected = ConnectedNodes(project, sts.Id, portId);
                if (connected.Count != 1)
                {
                    error = new StsPortConnectionError("STS_PORT_INCOMPLETE",
                        $"{sideLabel} 路输入端口 {portId} 必须连接到一台三相母线");
                    return null;
                }
                var other = connected[0];
                if (other.TemplateId != "ac_bus"
                    && !(allowDiesel && other.TemplateId == TopologyTemplates.DieselGeneratorId))
                {
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        allowDiesel
                            ? $"{sideLabel} 路输入端口 {portId} 只能连接到交流母线或直连一台柴发机组，当前为「{other.Label}」"
                            : $"{sideLabel} 路输入端口 {portId} 只能连接到交流母线，当前为「{other.Label}」");
                    return null;
                }
                if (groupBus == null)
                    groupBus = other;
                else if (groupBus.Id != other.Id)
                {
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        $"{sideLabel} 路三相端口必须连接到同一台母线");
                    return null;
                }
            }
            return groupBus;
        }

        private static TopologyNode? ResolveOutputLoad(
            TopologyProject project,
            TopologyNode sts,
            StsVoltageProfile profile,
            out double protectedP,
            out double protectedQ,
            out StsPortConnectionError? error)
        {
            protectedP = 0;
            protectedQ = 0;
            error = null;
            TopologyNode? target = null;
            foreach (var portId in OutputPortIds)
            {
                var connected = ConnectedNodes(project, sts.Id, portId);
                if (connected.Count != 1)
                {
                    error = new StsPortConnectionError("STS_PORT_INCOMPLETE",
                        $"受保护输出端口 {portId} 必须连接到一台专用受保护母线（ac_bus）或三相负载（load）");
                    return null;
                }
                var other = connected[0];
                if (other.TemplateId is not ("load" or "ac_bus"))
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出端口 {portId} 只能连接专用受保护母线（ac_bus）或受保护负载（load），当前为「{other.Label}」");
                    return null;
                }
                if (target == null)
                    target = other;
                else if (target.Id != other.Id)
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        "STS 三相输出端口必须连接到同一台受保护母线或同一台受保护负载");
                    return null;
                }
            }

            if (target!.TemplateId == "ac_bus")
            {
                var protectedBus = ResolveProtectedBus(project, sts, target, profile, out protectedP, out protectedQ, out error);
                return error == null ? protectedBus : null;
            }
            var load = target;
            var extra = project.Edges.Any(e =>
                (e.FromNodeId == load.Id || e.ToNodeId == load.Id)
                && !IsStsOutputEdge(e, sts.Id, load.Id));
            if (extra)
            {
                error = new StsPortConnectionError("STS_LOAD_EXTRA_CONNECTION",
                    $"受保护负载「{LoadLabel(load)}」只能由 STS 的输出端口供电，不能再连接到其它母线或设备");
                return null;
            }

            error = AccumulateProtectedLoad(load, profile, ref protectedP, ref protectedQ);
            if (error != null) return null;
            return load;
        }

        /// <summary>
        /// 专用受保护负载母线：只能由这一台 STS 的三相输出供电，下游只能直接挂 load；
        /// 下游多台 load 的有功/无功相加后作为本 STS 的受保护负载，空载时为 0/0。
        /// </summary>
        private static TopologyNode? ResolveProtectedBus(
            TopologyProject project,
            TopologyNode sts,
            TopologyNode bus,
            StsVoltageProfile profile,
            out double protectedP,
            out double protectedQ,
            out StsPortConnectionError? error)
        {
            protectedP = 0;
            protectedQ = 0;
            error = null;
            var loads = new List<TopologyNode>();
            foreach (var edge in project.Edges)
            {
                string? otherId = edge.FromNodeId == bus.Id ? edge.ToNodeId
                    : edge.ToNodeId == bus.Id ? edge.FromNodeId : null;
                if (otherId == null) continue;
                if (otherId == sts.Id)
                {
                    if (!IsStsOutputEdge(edge, sts.Id, bus.Id))
                    {
                        error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                            $"受保护母线「{BusLabel(bus)}」只能由 STS「{sts.Label}」的三相输出端口供电，不能接入该 STS 的输入侧或其它路径");
                        return null;
                    }
                    continue;
                }
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other?.TemplateId != "load")
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(bus)}」是 STS 的专用输出母线，只能连接 load 负载，不能连接「{other?.Label ?? otherId}」或其它电源、母联和设备");
                    return null;
                }
                if (loads.All(n => n.Id != other.Id))
                    loads.Add(other);
            }

            foreach (var load in loads)
            {
                error = ValidateBusLoadConnections(project, bus, load);
                if (error != null) return null;
                error = AccumulateProtectedLoad(load, profile, ref protectedP, ref protectedQ);
                if (error != null) return null;
            }
            if (!double.IsFinite(protectedP) || !double.IsFinite(protectedQ))
            {
                error = new StsPortConnectionError("STS_LOAD_INVALID",
                    $"受保护母线「{BusLabel(bus)}」下游负载有功/无功合计必须为有限值");
                return null;
            }
            return bus;
        }

        private static StsPortConnectionError? ValidateBusLoadConnections(
            TopologyProject project, TopologyNode bus, TopologyNode load)
        {
            var busTpl = TopologyTemplates.Get(bus.TemplateId);
            foreach (var (portId, phase) in new[] { ("a", "A"), ("b", "B"), ("c", "C") })
            {
                var edges = project.Edges.Where(e =>
                    (e.FromNodeId == load.Id && e.FromPortId == portId)
                    || (e.ToNodeId == load.Id && e.ToPortId == portId)).ToList();
                if (edges.Count != 1)
                {
                    return new StsPortConnectionError("STS_LOAD_EXTRA_CONNECTION",
                        $"受保护母线「{BusLabel(bus)}」下游负载「{LoadLabel(load)}」的 A/B/C 三相必须各一根线全部接到该保护母线");
                }
                var edge = edges[0];
                string otherId;
                string otherPortId;
                if (edge.FromNodeId == load.Id)
                {
                    otherId = edge.ToNodeId;
                    otherPortId = edge.ToPortId;
                }
                else
                {
                    otherId = edge.FromNodeId;
                    otherPortId = edge.FromPortId;
                }
                var busPort = busTpl?.Ports.FirstOrDefault(p => p.Id == otherPortId);
                if (otherId != bus.Id || busPort?.Kind != "ac_phase"
                    || !string.Equals(busPort.Phase, phase, StringComparison.OrdinalIgnoreCase))
                {
                    return new StsPortConnectionError("STS_LOAD_EXTRA_CONNECTION",
                        $"受保护母线「{BusLabel(bus)}」下游负载「{LoadLabel(load)}」的 {phase} 相必须对应接到该保护母线的 {phase} 相，不能接到其它母线或错相");
                }
            }
            if (project.Edges.Any(e => (e.FromNodeId == load.Id || e.ToNodeId == load.Id)
                    && !(e.FromNodeId == bus.Id || e.ToNodeId == bus.Id)))
            {
                return new StsPortConnectionError("STS_LOAD_EXTRA_CONNECTION",
                    $"受保护母线「{BusLabel(bus)}」下游负载「{LoadLabel(load)}」只能由该保护母线供电，不能再连接其它设备");
            }
            return null;
        }

        private static StsPortConnectionError? AccumulateProtectedLoad(
            TopologyNode load,
            StsVoltageProfile profile,
            ref double protectedP,
            ref double protectedQ)
        {
            double ratedV = TopologyParamHelper.GetDouble(load.Parameters, "ratedVoltage", 0);
            if (ratedV > 1 && Math.Abs(ratedV - profile.NominalLineVoltageV) > 1.0)
            {
                return new StsPortConnectionError("STS_LOAD_VOLTAGE_MISMATCH",
                    $"受保护负载「{LoadLabel(load)}」额定电压 {ratedV:0.##} V 与 STS {profile.NominalLineVoltageV:0} V 档案不匹配");
            }

            double rawP = TopologyParamHelper.GetDouble(load.Parameters, "activePowerKw", 0);
            double rawQ = TopologyParamHelper.GetDouble(load.Parameters, "reactivePowerKvar", 0);
            if (!double.IsFinite(rawP) || rawP > 0 || !double.IsFinite(rawQ))
            {
                return new StsPortConnectionError("STS_LOAD_INVALID",
                    $"受保护负载「{LoadLabel(load)}」有功必须 ≤0（负值表示消耗）且无功必须为有限值");
            }
            protectedP += -rawP;
            protectedQ += rawQ;
            return null;
        }

        private static List<TopologyNode> ConnectedNodes(TopologyProject project, string stsId, string portId)
        {
            var result = new List<TopologyNode>();
            foreach (var e in project.Edges)
            {
                string? otherId = null;
                if (e.FromNodeId == stsId && e.FromPortId == portId) otherId = e.ToNodeId;
                else if (e.ToNodeId == stsId && e.ToPortId == portId) otherId = e.FromNodeId;
                if (otherId == null) continue;
                var n = project.Nodes.FirstOrDefault(x => x.Id == otherId);
                if (n != null && result.All(x => x.Id != n.Id)) result.Add(n);
            }
            return result;
        }

        private static bool IsStsPortEdge(TopologyEdge edge, string stsId) =>
            (edge.FromNodeId == stsId && AllPortIds.Contains(edge.FromPortId, StringComparer.Ordinal))
            || (edge.ToNodeId == stsId && AllPortIds.Contains(edge.ToPortId, StringComparer.Ordinal));

        private static bool IsPortEdgeOn(TopologyEdge edge, string[] portIds, out string otherNodeId)
        {
            otherNodeId = string.Empty;
            if (portIds.Contains(edge.FromPortId, StringComparer.Ordinal))
            {
                otherNodeId = edge.ToNodeId;
                return true;
            }
            if (portIds.Contains(edge.ToPortId, StringComparer.Ordinal))
            {
                otherNodeId = edge.FromNodeId;
                return true;
            }
            return false;
        }

        private static bool IsStsOutputEdge(TopologyEdge e, string stsId, string loadId) =>
            ((e.FromNodeId == stsId && e.ToNodeId == loadId && OutputPortIds.Contains(e.FromPortId, StringComparer.Ordinal))
             || (e.ToNodeId == stsId && e.FromNodeId == loadId && OutputPortIds.Contains(e.ToPortId, StringComparer.Ordinal)));

        private static double BusNominal(TopologyNode bus) =>
            TopologyParamHelper.GetDouble(bus.Parameters, "nominalVoltage", 0);

        private static string BusLabel(TopologyNode bus) =>
            string.IsNullOrWhiteSpace(bus.Label) ? bus.Id : bus.Label;

        private static string LoadLabel(TopologyNode load) =>
            !string.IsNullOrWhiteSpace(load.Label)
                ? load.Label!
                : (!string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(load.Parameters, "name"))
                    ? TopologyParamHelper.GetString(load.Parameters, "name")
                    : load.Id);
    }
}
