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
    internal sealed record DieselDirectStsInput(TopologyNode Sts, StsSourceId Source);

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
        /// 柴发 ac_a/ac_b/ac_c 分别直连同一台 STS 的 A 路或 B 路三相输入时返回该 STS 与侧别。
        /// A 路直连映射到 BUS_35_MAINS 专用电源分区；B 路直连映射 BUS_35，均不要求物理站用母线。
        /// </summary>
        public static DieselDirectStsInput? FindDirectStsInput(TopologyProject project, TopologyNode diesel)
        {
            var a = FindOnSideCore(project, diesel, "a_in_");
            if (a != null) return new DieselDirectStsInput(a, StsSourceId.A);
            var b = FindOnSideCore(project, diesel, "b_in_");
            return b == null ? null : new DieselDirectStsInput(b, StsSourceId.B);
        }

        public static TopologyNode? FindDirectStsBInput(TopologyProject project, TopologyNode diesel) =>
            FindDirectStsInput(project, diesel) is { Source: StsSourceId.B } direct ? direct.Sts : null;

        private static TopologyNode? FindOnSideCore(TopologyProject project, TopologyNode diesel, string prefix)
        {
            var phasePairs = new[]
            {
                (DieselPort: "ac_a", StsPort: prefix + "a"),
                (DieselPort: "ac_b", StsPort: prefix + "b"),
                (DieselPort: "ac_c", StsPort: prefix + "c")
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

            var a = ResolveInputGroup(project, sts, SourceAPortIds, "A", allowDiesel: true, out var aError);
            if (aError != null) return aError;
            var b = ResolveInputGroup(project, sts, SourceBPortIds, "B", allowDiesel: true, out var bError);
            if (bError != null) return bError;

            var mapping = TopologyElectricalMapper.Map(project);
            string aRuntime;
            double aV;
            if (a!.TemplateId == TopologyTemplates.DieselGeneratorId)
            {
                if (profile.Id != StsVoltageProfileCatalog.Mv35kId)
                    return new StsPortConnectionError("STS_SOURCE_A_UNSUPPORTED",
                        $"A 路直连柴发仅适用于 35 kV STS，当前档案为 {profile.DisplayName}");
                aRuntime = RuntimeBusIds.Station35Mains;
                aV = TopologyParamHelper.GetDouble(a.Parameters, "acNominalLineVoltageV", 0);
            }
            else
            {
                if (!mapping.BusRuntimeIds.TryGetValue(a.Id, out var aRaw))
                    return new StsPortConnectionError("STS_SOURCE_A_UNSUPPORTED",
                        $"A 路母线「{BusLabel(a)}」未映射到当前径向网络运行时母线");
                // 35 kV 站用母线接到 A 路时代表市电检测等值侧；直连柴发则直接独占 Mains 分区。
                aRuntime = profile.Id == StsVoltageProfileCatalog.Mv35kId
                    && string.Equals(aRaw, RuntimeBusIds.Station35, StringComparison.Ordinal)
                    ? RuntimeBusIds.Station35Mains
                    : aRaw;
                aV = BusNominal(a);
            }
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

            string bRuntime = bRaw;

            if (string.Equals(aRuntime, bRuntime, StringComparison.Ordinal))
                return new StsPortConnectionError("STS_SOURCE_SAME", "A/B 两路输入不能是同一路母线");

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
            var pcsAssets = new List<TopologyNode>();
            var pvAssets = new List<TopologyNode>();
            var pvTransformers = new List<TopologyNode>();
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
                if (other == null)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(bus)}」下游节点 {otherId} 不存在");
                    return null;
                }
                if (other.TemplateId == "load")
                {
                    if (loads.All(n => n.Id != other.Id)) loads.Add(other);
                }
                else if (other.TemplateId == "pcs")
                {
                    if (pcsAssets.All(n => n.Id != other.Id)) pcsAssets.Add(other);
                }
                else if (other.TemplateId == "pv_unit")
                {
                    if (pvAssets.All(n => n.Id != other.Id)) pvAssets.Add(other);
                }
                else if (other.TemplateId == "transformer"
                    && !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(other.Parameters, "pvuId")))
                {
                    if (pvTransformers.All(n => n.Id != other.Id)) pvTransformers.Add(other);
                }
                else
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(bus)}」可连接 load、pcs 或 pv_unit，不能连接「{other.Label}」或其它电网/母联/开关设备");
                    return null;
                }
            }

            foreach (var load in loads)
            {
                error = ValidateBusLoadConnections(project, bus, load);
                if (error != null) return null;
                error = AccumulateProtectedLoad(load, profile, ref protectedP, ref protectedQ);
                if (error != null) return null;
            }
            foreach (var asset in pcsAssets.Concat(pvAssets))
            {
                error = ValidateBusAssetAcConnections(project, bus, asset);
                if (error != null) return null;
                var assetProfileV = asset.TemplateId == "pcs"
                    ? TopologyParamHelper.GetDouble(asset.Parameters, "acVoltage", 0)
                    : TopologyParamHelper.GetDouble(asset.Parameters, "acVoltage", 0);
                if (Math.Abs(assetProfileV - profile.NominalLineVoltageV) > 1.0)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                        $"受保护母线资产「{LoadLabel(asset)}」交流额定电压 {assetProfileV:0.##} V 与 STS {profile.NominalLineVoltageV:0} V 档案不一致");
                    return null;
                }
                if (asset.TemplateId == "pcs")
                {
                    double rated = TopologyParamHelper.GetDouble(asset.Parameters, "pcsRatedPowerKw", 0);
                    double max = TopologyParamHelper.GetDouble(asset.Parameters, "pcsMaxPowerKw", 0);
                    double eff = TopologyParamHelper.GetDouble(asset.Parameters, "pcsEfficiency", 0.99);
                    if (!double.IsFinite(rated) || rated <= 0 || !double.IsFinite(max) || max < rated
                        || !double.IsFinite(eff) || eff <= 0 || eff > 1)
                    {
                        error = new StsPortConnectionError("STS_OUTPUT_ASSET_CONFIG_INVALID",
                            $"受保护母线储能「{LoadLabel(asset)}」额定/最大功率或效率无效");
                        return null;
                    }
                }
            }
            foreach (var xf in pvTransformers)
            {
                string pvuId = TopologyParamHelper.GetString(xf.Parameters, "pvuId");
                var group = TopologyValidator.ListPvBranches(project)
                    .FirstOrDefault(g => g.Unit.Id == pvuId);
                var bound = TopologyValidator.TransformersOfPvu(project, pvuId);
                if (group == null || bound.Count != 1 || bound[0].Id != xf.Id)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                        $"受保护母线变压器「{LoadLabel(xf)}」必须唯一绑定一个含 pv_pcs 支路的光伏单元");
                    return null;
                }
                error = ValidateBusAssetAcConnections(
                    project, bus, xf, new[] { ("pri_a", "A"), ("pri_b", "B"), ("pri_c", "C") });
                if (error != null) return null;
                double primaryV = TopologyParamHelper.GetDouble(xf.Parameters, "primaryVoltage", 0);
                if (Math.Abs(primaryV - profile.NominalLineVoltageV) > 1.0)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                        $"保护母线光伏箱变「{LoadLabel(xf)}」一次电压 {primaryV:0.##} V 与 STS {profile.NominalLineVoltageV:0} V 档案不一致");
                    return null;
                }
                // 输出侧当前只折叠“专用光伏箱变 + 690V 汇集 + pv_pcs + 方阵”；
                // 二次侧若混接负荷、储能或其它电源，不能静默计入内部光伏单元。
                var secondaryBuses = DirectNeighbors(project, xf.Id)
                    .Where(n => n.TemplateId == "ac_bus" && n.Id != bus.Id).ToList();
                if (secondaryBuses.Count == 0)
                {
                    error = new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                        $"保护母线光伏箱变「{LoadLabel(xf)}」缺少二次交流母线");
                    return null;
                }
                var allowedBranchIds = group.Branches.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var sec in secondaryBuses)
                {
                    var neighbours = DirectNeighbors(project, sec.Id)
                        .Where(n => n.Id != xf.Id).ToList();
                    if (neighbours.Count == 0
                        || neighbours.Any(n => n.TemplateId != "pv_pcs" || !allowedBranchIds.Contains(n.Id)))
                    {
                        error = new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                            $"受保护母线「{BusLabel(bus)}」上的光伏箱变「{LoadLabel(xf)}」二次侧只能接该光伏单元的 pv_pcs 支路，不能混接负荷、储能、其它电源或电网");
                        return null;
                    }
                }
                foreach (var branch in group.Branches)
                {
                    error = ValidateBranchAcConnections(project, secBus: secondaryBuses, branch);
                    if (error != null) return null;
                }
            }
            if (!double.IsFinite(protectedP) || !double.IsFinite(protectedQ))
            {
                error = new StsPortConnectionError("STS_LOAD_INVALID",
                    $"受保护母线「{BusLabel(bus)}」下游负载有功/无功合计必须为有限值");
                return null;
            }
            return bus;
        }

        private static StsPortConnectionError? ValidateBusAssetAcConnections(
            TopologyProject project, TopologyNode bus, TopologyNode asset,
            (string PortId, string Phase)[]? customPorts = null)
        {
            var busTpl = TopologyTemplates.Get(bus.TemplateId);
            var assetTpl = TopologyTemplates.Get(asset.TemplateId);
            foreach (var (portId, phase) in customPorts ?? new[]
            {
                ("ac_a", "A"), ("ac_b", "B"), ("ac_c", "C")
            })
            {
                if (assetTpl?.Ports.FirstOrDefault(p => p.Id == portId) == null)
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_PORT_MISSING",
                        $"受保护母线资产「{LoadLabel(asset)}」缺少交流端口 {portId}");
                }
                var edges = project.Edges.Where(e =>
                    (e.FromNodeId == asset.Id && e.FromPortId == portId)
                    || (e.ToNodeId == asset.Id && e.ToPortId == portId)).ToList();
                if (edges.Count != 1)
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护母线资产「{LoadLabel(asset)}」的 A/B/C 三相必须各一根线全部接到保护母线");
                }
                var edge = edges[0];
                string otherId, otherPortId;
                if (edge.FromNodeId == asset.Id)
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
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护母线资产「{LoadLabel(asset)}」的 {phase} 相必须对应接到保护母线的 {phase} 相，不能接到其它母线或错相");
                }
            }
            return null;
        }

        private static StsPortConnectionError? ValidateBranchAcConnections(
            TopologyProject project, List<TopologyNode> secBus, TopologyNode branch)
        {
            var branchTpl = TopologyTemplates.Get(branch.TemplateId);
            foreach (var (portId, phase) in new[] { ("ac_a", "A"), ("ac_b", "B"), ("ac_c", "C") })
            {
                if (branchTpl?.Ports.FirstOrDefault(p => p.Id == portId) == null)
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID", $"光伏支路「{LoadLabel(branch)}」缺少端口 {portId}");
                var edges = project.Edges.Where(e =>
                    (e.FromNodeId == branch.Id && e.FromPortId == portId)
                    || (e.ToNodeId == branch.Id && e.ToPortId == portId)).ToList();
                if (edges.Count != 1)
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE", $"光伏支路「{LoadLabel(branch)}」交流三相必须全部接入箱变二次母线");
                var edge = edges[0];
                string otherId = edge.FromNodeId == branch.Id ? edge.ToNodeId : edge.FromNodeId;
                string otherPortId = edge.FromNodeId == branch.Id ? edge.ToPortId : edge.FromPortId;
                var bus = secBus.FirstOrDefault(b => b.Id == otherId);
                var busPort = bus == null ? null : TopologyTemplates.Get(bus.TemplateId)?.Ports.FirstOrDefault(p => p.Id == otherPortId);
                if (bus == null || busPort == null || busPort.Kind != "ac_phase"
                    || !string.Equals(busPort.Phase, phase, StringComparison.OrdinalIgnoreCase))
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                        $"光伏支路「{LoadLabel(branch)}」{phase} 相必须接到箱变二次母线的对应相，不能错相或接往站用母线");
                }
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
