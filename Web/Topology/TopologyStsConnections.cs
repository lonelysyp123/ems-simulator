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
            // 包含直连负载、保护母线直挂负载与经馈线断路器连接的负载；分闸馈线也不得回落到站级基础 Load。
            return TopologyStsOutputAssets.Collect(project).LoadIds;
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
            if (b != null) return new DieselDirectStsInput(b, StsSourceId.B);
            foreach (var breaker in DirectNeighbors(project, diesel.Id)
                         .Where(n => n.TemplateId == "ac_breaker" && IsClosedAcBreaker(n)))
            {
                if (!TryResolveBreakerGroupTarget(
                        project, diesel.Id, new[] { "ac_a", "ac_b", "ac_c" }, breaker,
                        out var target, out var targetPorts, out _)
                    || target?.TemplateId != TopologyTemplates.StsId)
                    continue;
                if (new[] { "a_in_a", "a_in_b", "a_in_c" }
                    .SequenceEqual(targetPorts, StringComparer.OrdinalIgnoreCase))
                    return new DieselDirectStsInput(target, StsSourceId.A);
                if (new[] { "b_in_a", "b_in_b", "b_in_c" }
                    .SequenceEqual(targetPorts, StringComparer.OrdinalIgnoreCase))
                    return new DieselDirectStsInput(target, StsSourceId.B);
            }
            return null;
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

            var aImmediate = ResolveInputGroup(project, sts, SourceAPortIds, "A", allowDiesel: true, out var aError);
            if (aError != null) return aError;
            var bImmediate = ResolveInputGroup(project, sts, SourceBPortIds, "B", allowDiesel: true, out var bError);
            if (bError != null) return bError;
            var a = ResolveInputAcrossBreaker(project, sts, SourceAPortIds, aImmediate!, out var aBreakerError);
            if (aBreakerError != null) return aBreakerError;
            var b = ResolveInputAcrossBreaker(project, sts, SourceBPortIds, bImmediate!, out var bBreakerError);
            if (bBreakerError != null) return bBreakerError;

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
            else if (a.TemplateId == "transformer")
            {
                if (!TryResolveDirectTransformerBus(project, a, out var aTransformerBus, out aV, out var transformerError))
                    return new StsPortConnectionError("STS_SOURCE_A_UNSUPPORTED",
                        $"A 路变压器「{a.Label}」副边无法绑定运行母线：{transformerError}");
                aRuntime = profile.Id == StsVoltageProfileCatalog.Mv35kId
                    && string.Equals(aTransformerBus, RuntimeBusIds.Station35, StringComparison.Ordinal)
                    ? RuntimeBusIds.Station35Mains
                    : aTransformerBus;
            }
            else if (a.TemplateId == "grid")
            {
                aRuntime = RuntimeBusIds.Grid;
                aV = TopologyParamHelper.GetDouble(a.Parameters, "outputVoltage", 0);
            }
            else if (a.TemplateId is "pcs" or "pv_unit" or "pv_pcs")
            {
                return new StsPortConnectionError("STS_SOURCE_A_UNSUPPORTED",
                    $"A 路已识别到「{a.Label}」电源出口，但当前径向运行时仅支持经同压交流母线或 35 kV 变压器/柴发绑定输入；请把该电源连到母线后再接 STS");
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
            else if (b.TemplateId == "transformer")
            {
                if (!TryResolveDirectTransformerBus(project, b, out bRaw, out _, out var transformerError))
                    return new StsPortConnectionError("STS_SOURCE_B_UNSUPPORTED",
                        $"B 路变压器「{b.Label}」副边无法绑定运行母线：{transformerError}");
            }
            else if (b.TemplateId == "grid")
            {
                bRaw = RuntimeBusIds.Grid;
            }
            else if (b.TemplateId is "pcs" or "pv_unit" or "pv_pcs")
            {
                return new StsPortConnectionError("STS_SOURCE_B_UNSUPPORTED",
                    $"B 路已识别到「{b.Label}」电源出口，但当前径向运行时仅支持经同压交流母线或 35 kV 变压器/柴发绑定输入；请把该电源连到母线后再接 STS");
            }
            else if (mapping.BusRuntimeIds.TryGetValue(b.Id, out var bMapped))
            {
                bRaw = bMapped;
            }
            else
            {
                return new StsPortConnectionError("STS_SOURCE_B_UNSUPPORTED",
                    $"B 路母线「{BusLabel(b)}」未映射到当前径向网络运行时母线");
            }

            string bRuntime = bRaw;

            if (string.Equals(aRuntime, bRuntime, StringComparison.Ordinal))
                return new StsPortConnectionError("STS_SOURCE_SAME", "A/B 两路输入不能是同一路母线");

            double bV = b.TemplateId == TopologyTemplates.DieselGeneratorId
                ? TopologyParamHelper.GetDouble(b.Parameters, "acNominalLineVoltageV", 0)
                : b.TemplateId == "transformer"
                    ? TopologyParamHelper.GetDouble(b.Parameters, "secondaryVoltage", 0)
                    : b.TemplateId == "grid"
                        ? TopologyParamHelper.GetDouble(b.Parameters, "outputVoltage", 0)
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

        private static bool TryResolveDirectTransformerBus(
            TopologyProject project,
            TopologyNode transformer,
            out string runtimeBusId,
            out double secondaryVoltage,
            out string error)
        {
            runtimeBusId = "";
            error = "";
            secondaryVoltage = TopologyParamHelper.GetDouble(transformer.Parameters, "secondaryVoltage", 0);
            if (!double.IsFinite(secondaryVoltage) || secondaryVoltage <= 1)
            {
                error = "缺少有效的二次额定电压";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(transformer.Parameters, "pvuId")))
            {
                error = "光伏箱变副边不属于通用站用/单元母线；请先经过对应交流母线";
                return false;
            }
            string emuId = TopologyParamHelper.GetString(transformer.Parameters, "emuId");
            if (!string.IsNullOrWhiteSpace(emuId))
            {
                var emu = project.Nodes.FirstOrDefault(n => n.Id == emuId && n.TemplateId == "emu");
                if (emu == null
                    || !project.Nodes.Any(n => n.TemplateId == "pcs"
                        && TopologyParamHelper.GetString(n.Parameters, "emuId") == emuId))
                {
                    error = "所属 EMU 不存在或不含 PCS，无法解析为单元 690 V 母线";
                    return false;
                }
                runtimeBusId = RuntimeBusIds.Unit690(TopologyElectricalMapper.IndexOfEmuWithPcs(project, emuId));
                return true;
            }
            int index = TopologyElectricalMapper.OrderedStationTransformers(project)
                .ToList().FindIndex(n => n.Id == transformer.Id);
            if (index < 0)
            {
                error = "不属于有效站用主变或已绑定的普通单元变";
                return false;
            }
            runtimeBusId = RuntimeBusIds.StationSection(index);
            return true;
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
                string otherPortId = ConnectedOtherPortId(project, sts.Id, portId, other.Id) ?? "";
                var otherContract = TopologyPortContracts.Describe(other, otherPortId);
                if (!TopologyPortContracts.CanConnectToStsInput(other, otherPortId))
                {
                    string directionHint = otherContract.Role == TopologyPortRole.AcTransformerPrimary
                        ? "变压器一次侧是受电端，必须使用二次侧 sec_a/sec_b/sec_c 向外供电"
                        : "该端口不是可接收供电的母线、串联开关或向外供电的三相交流端口";
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        $"{sideLabel} 路输入端口 {portId} 与「{other.Label}」的 {otherPortId} 端口供电方向不兼容：{directionHint}");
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

        private static TopologyNode? ResolveInputAcrossBreaker(
            TopologyProject project,
            TopologyNode sts,
            string[] stsPortIds,
            TopologyNode immediate,
            out StsPortConnectionError? error)
        {
            error = null;
            string ownerId = sts.Id;
            string[] ownerPorts = stsPortIds;
            TopologyNode target = immediate;
            string[] targetPorts = immediate.TemplateId == "ac_breaker"
                ? new string[stsPortIds.Length]
                : stsPortIds.Select(p => ConnectedOtherPortId(project, sts.Id, p, immediate.Id) ?? "")
                    .ToArray();

            // 沿端口逐级通过合闸串联断路器；每一级只验证“本设备三相端口 ↔ 开关 ↔ 对端三相端口”，
            // 最终只按对端设备端口的供电能力判断，不再按设备模板列允许清单。
            for (int depth = 0; target.TemplateId == "ac_breaker"; depth++)
            {
                if (depth >= 4)
                {
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        $"STS「{sts.Label}」输入侧串联了过多开关或形成环，请缩减为一条串联通路");
                    return null;
                }
                if (!IsClosedAcBreaker(target))
                {
                    error = new StsPortConnectionError("STS_INPUT_BREAKER_OPEN",
                        $"STS「{sts.Label}」输入侧三相断路器「{target.Label}」当前是分闸状态；输入路径必须合闸才能映射电源，合闸后再应用");
                    return null;
                }
                var passedBreaker = target;
                if (!TryResolveBreakerGroupTarget(project, ownerId, ownerPorts, passedBreaker,
                        out var next, out var nextPorts, out var detail) || next == null)
                {
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        $"STS「{sts.Label}」输入侧断路器「{passedBreaker.Label}」三相通路不完整：{detail}");
                    return null;
                }
                ownerId = passedBreaker.Id;
                ownerPorts = next.Id == passedBreaker.Id
                    ? nextPorts
                    : nextPorts.Select(p => ConnectedOtherPortId(project, next.Id, p, passedBreaker.Id))
                        .Where(p => p != null).Cast<string>().ToArray();
                if (ownerPorts.Length != stsPortIds.Length)
                {
                    error = new StsPortConnectionError("STS_PORT_BUS",
                        $"STS「{sts.Label}」输入侧断路器「{passedBreaker.Label}」的三相出口不完整");
                    return null;
                }
                target = next;
                targetPorts = nextPorts;
            }

            if (target.TemplateId == "ac_bus") return target;
            bool supplyDirection = TopologyPortContracts.IsThreePhaseSupplyGroup(target, targetPorts);
            if (!supplyDirection)
            {
                string hint = targetPorts.Length > 0
                    && TopologyPortContracts.Describe(target, targetPorts[0]).Role == TopologyPortRole.AcTransformerPrimary
                    ? "变压器必须使用二次侧 sec_a/sec_b/sec_c 向外供电，一次侧是受电端"
                    : "该端口不是向外供电的三相出口";
                error = new StsPortConnectionError("STS_PORT_BUS",
                    $"{sts.Label} 输入通路末端「{target.Label}」不能作为电源：{hint}");
                return null;
            }
            return target;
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
                        $"受保护输出端口 {portId} 必须连接到同一台负载、光伏、储能、变压器、专用受保护母线或输出总断路器");
                    return null;
                }
                var other = connected[0];
                string otherPortId = ConnectedOtherPortId(project, sts.Id, portId, other.Id) ?? "";
                if (!TopologyPortContracts.CanConnectToStsOutput(other, otherPortId))
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出端口 {portId} 只能连接负载、光伏、储能、变压器、专用受保护母线，或经一台合闸的三相输出断路器连接它们，当前为「{other.Label}」");
                    return null;
                }
                if (target == null)
                    target = other;
                else if (target.Id != other.Id)
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        "STS 三相输出端口必须连接到同一台负载、光伏、储能、变压器或受保护母线");
                    return null;
                }
            }

            TopologyNode? outputBreaker = null;
            string[]? breakerTargetPorts = null;
            if (target!.TemplateId == "ac_breaker")
            {
                outputBreaker = target;
                if (!IsClosedAcBreaker(outputBreaker))
                {
                    error = new StsPortConnectionError("STS_OUTPUT_BREAKER_OPEN",
                        $"STS「{sts.Label}」输出侧三相断路器「{outputBreaker.Label}」当前是分闸状态；输出路径必须合闸才能映射受保护负载，合闸后再应用");
                    return null;
                }
                if (!TryResolveBreakerGroupTarget(project, sts.Id, OutputPortIds, outputBreaker,
                        out target, out breakerTargetPorts, out var detail) || target == null)
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS「{sts.Label}」经断路器「{outputBreaker.Label}」的三相输出不完整：{detail}");
                    return null;
                }
                string targetPortId = breakerTargetPorts.FirstOrDefault() ?? "";
                if (target == null || !TopologyPortContracts.CanTerminateStsOutput(target, targetPortId))
                {
                    error = new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出经断路器「{outputBreaker.Label}」后只能连接负载、光伏、储能、变压器或专用受保护母线，当前为「{target?.Label}」");
                    return null;
                }
            }

            if (target!.TemplateId == "ac_bus")
            {
                var protectedBus = ResolveProtectedBus(project, sts, target, profile,
                    outputBreaker, out protectedP, out protectedQ, out error);
                return error == null ? protectedBus : null;
            }

            error = ValidateStsOutputAssetConnections(
                project, sts, target!, outputBreaker, breakerTargetPorts);
            if (error != null) return null;

            if (target!.TemplateId is "pv_unit" or "pv_pcs")
            {
                error = ValidateProtectedAcAsset(target, profile.NominalLineVoltageV);
                return error == null ? target : null;
            }
            if (target.TemplateId == "pcs")
            {
                error = ValidateProtectedAcAsset(target, profile.NominalLineVoltageV);
                return error == null ? target : null;
            }
            if (target.TemplateId == "transformer")
            {
                var outputRoot = new TopologyNode
                {
                    Id = $"{sts.Id}:output",
                    TemplateId = "ac_bus",
                    Label = $"STS「{sts.Label}」输出"
                };
                if (!string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(target.Parameters, "pvuId")))
                {
                    error = ValidateProtectedPvTransformer(
                        project, outputRoot, target, profile.NominalLineVoltageV);
                    return error == null ? target : null;
                }
                if (!TopologyProtectedNetworkGraphBuilder.TryBuildDirectTransformerBranch(
                        project, target, out var branch, out var branchError)
                    || branch == null)
                {
                    error = branchError ?? new StsPortConnectionError(
                        "STS_OUTPUT_ASSET_INVALID", $"STS 输出侧变压器「{target.Label}」二次支路无法解析");
                    return null;
                }
                error = ValidateProtectedGeneralTransformer(
                    project, outputRoot, target, profile.NominalLineVoltageV,
                    branch, ref protectedP, ref protectedQ);
                return error == null ? target : null;
            }
            if (target.TemplateId != "load")
            {
                error = new StsPortConnectionError("STS_PORT_LOAD",
                    $"STS 输出端设备「{target.Label}」当前没有受保护运行适配器；光伏请使用 pv_pcs / pv_unit 或绑定 pvu 的箱变，储能请使用 pcs");
                return null;
            }
            var load = target;
            var extra = project.Edges.Any(e =>
                (e.FromNodeId == load.Id || e.ToNodeId == load.Id)
                && !IsStsOutputEdge(e, sts.Id, load.Id)
                && !(outputBreaker != null
                    && (e.FromNodeId == outputBreaker.Id || e.ToNodeId == outputBreaker.Id)));
            if (extra)
            {
                error = new StsPortConnectionError("STS_LOAD_EXTRA_CONNECTION",
                    $"受保护负载「{LoadLabel(load)}」只能由 STS 的输出端口供电，不能再连接到其它母线或设备");
                return null;
            }

            error = AccumulateProtectedLoad(load, profile.NominalLineVoltageV, ref protectedP, ref protectedQ);
            if (error != null) return null;
            return load;
        }

        private static StsPortConnectionError? ValidateStsOutputAssetConnections(
            TopologyProject project,
            TopologyNode sts,
            TopologyNode asset,
            TopologyNode? outputBreaker,
            string[]? breakerTargetPorts)
        {
            var expectedPorts = ExpectedProtectedAssetPorts(asset);
            if (expectedPorts.Length == 0)
            {
                return new StsPortConnectionError("STS_PORT_LOAD",
                    $"STS 输出端设备「{asset.Label}」没有可接受受保护供电的三相交流受电端口");
            }
            if (outputBreaker != null)
            {
                if (!expectedPorts.Select(x => x.PortId)
                    .SequenceEqual(breakerTargetPorts ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase))
                {
                    return new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出经断路器「{outputBreaker.Label}」后，设备「{asset.Label}」必须使用 {string.Join("/", expectedPorts.Select(x => x.PortId))} 端口按相对应接入");
                }
                return null;
            }

            foreach (var (portId, phase) in expectedPorts)
            {
                var matchingEdges = project.Edges.Where(e =>
                    (e.FromNodeId == asset.Id && e.FromPortId == portId)
                    || (e.ToNodeId == asset.Id && e.ToPortId == portId)).ToList();
                if (matchingEdges.Count != 1)
                {
                    return new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出直连「{asset.Label}」时，{phase} 相必须按相接到端口 {portId}");
                }
                var edge = matchingEdges[0];
                string otherId = edge.FromNodeId == asset.Id ? edge.ToNodeId : edge.FromNodeId;
                string otherPortId = edge.FromNodeId == asset.Id ? edge.ToPortId : edge.FromPortId;
                int index = phase == "A" ? 0 : phase == "B" ? 1 : 2;
                if (otherId != sts.Id || otherPortId != OutputPortIds[index])
                {
                    return new StsPortConnectionError("STS_PORT_LOAD",
                        $"STS 输出「{OutputPortIds[index]}」必须按相对应直接接到「{asset.Label}」的 {portId}（{phase} 相）");
                }
            }
            return null;
        }

        /// <summary>
        /// 专用受保护输出网络：根母线只能由这一台 STS 供电；下游按端口角色连接负载、
        /// 储能、光伏、专用光伏箱变、通用变压器支路或其馈线断路器。
        /// </summary>
        private static TopologyNode? ResolveProtectedBus(
            TopologyProject project,
            TopologyNode sts,
            TopologyNode bus,
            StsVoltageProfile profile,
            TopologyNode? outputBreaker,
            out double protectedP,
            out double protectedQ,
            out StsPortConnectionError? error)
        {
            protectedP = 0;
            protectedQ = 0;
            error = null;
            if (!TopologyProtectedNetworkGraphBuilder.TryBuild(
                    project, sts, bus, outputBreaker, out var graph, out var graphError)
                || graph == null)
            {
                error = graphError ?? new StsPortConnectionError(
                    "STS_OUTPUT_BUS_SHARED", $"受保护母线「{BusLabel(bus)}」下游连接无法解析");
                return null;
            }
            error = ValidateProtectedLevel(
                project, graph, profile.NominalLineVoltageV, ref protectedP, ref protectedQ);
            if (error != null) return null;
            if (!double.IsFinite(protectedP) || !double.IsFinite(protectedQ))
            {
                error = new StsPortConnectionError("STS_LOAD_INVALID",
                    $"受保护母线「{BusLabel(bus)}」下游负载有功/无功合计必须为有限值");
                return null;
            }
            return bus;
        }

        private static StsPortConnectionError? ValidateProtectedLevel(
            TopologyProject project,
            TopologyProtectedBusGraph graph,
            double expectedVoltage,
            ref double protectedP,
            ref double protectedQ)
        {
            if (graph.Bus == null)
            {
                var transformer = graph.SourceTransformer;
                if (transformer == null)
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                        "受保护变压器二次侧网络缺少上级变压器");
                foreach (var link in graph.Links)
                {
                    var asset = link.Asset;
                    var directError = ValidateTransformerDirectAssetConnections(project, transformer, asset);
                    if (directError != null) return directError;
                    if (asset.TemplateId == "load")
                    {
                        var loadError = AccumulateProtectedLoad(asset, expectedVoltage, ref protectedP, ref protectedQ);
                        if (loadError != null) return loadError;
                    }
                    else if (asset.TemplateId is "pcs" or "pv_unit" or "pv_pcs")
                    {
                        var assetError = ValidateProtectedAcAsset(asset, expectedVoltage);
                        if (assetError != null) return assetError;
                    }
                    else
                    {
                        return new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                            $"受保护变压器「{transformer.Label}」二次侧直挂设备「{asset.Label}」暂不支持；请接负载、PCS、光伏 PCS、光伏单元或二次母线");
                    }
                }
                return null;
            }

            var bus = graph.Bus;
            double busVoltage = BusNominal(bus);
            if (busVoltage > 1 && Math.Abs(busVoltage - expectedVoltage) > 1.0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                    $"受保护母线「{BusLabel(bus)}」额定电压 {busVoltage:0.##} V 与上级供电电压 {expectedVoltage:0.##} V 不一致");
            }

            foreach (var link in graph.Links)
            {
                var asset = link.Asset;
                var expectedPorts = ExpectedProtectedAssetPorts(asset);
                if (link.FeederBreaker != null)
                {
                    if (expectedPorts.Length == 0
                        || !expectedPorts.Select(x => x.PortId)
                            .SequenceEqual(link.AssetPorts ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase))
                    {
                        return new StsPortConnectionError("STS_OUTPUT_FEEDER_BREAKER_INVALID",
                            $"馈线断路器「{link.FeederBreaker.Label}」另一侧必须按相连接负载、PCS、光伏 PCS、光伏单元、光伏箱变或通用变压器，当前为「{asset.Label}」");
                    }
                }
                else if (expectedPorts.Length == 0)
                {
                    return new StsPortConnectionError("STS_OUTPUT_BUS_SHARED",
                        $"受保护母线「{BusLabel(bus)}」不能连接「{asset.Label}」：该设备没有可接受保护供电的受电端口，或属于电网/母联设备");
                }

                // 分闸馈线仍属于受保护子网并从站级剔除，但运行配置中不投入，故不累计功率。
                if (!link.Active) continue;

                if (asset.TemplateId == "load")
                {
                    if (link.FeederBreaker == null)
                    {
                        var connError = ValidateBusLoadConnections(project, bus, asset);
                        if (connError != null) return connError;
                    }
                    var loadError = AccumulateProtectedLoad(asset, expectedVoltage, ref protectedP, ref protectedQ);
                    if (loadError != null) return loadError;
                }
                else if (asset.TemplateId is "pcs" or "pv_unit" or "pv_pcs")
                {
                    if (link.FeederBreaker == null)
                    {
                        var connError = ValidateBusAssetAcConnections(project, bus, asset);
                        if (connError != null) return connError;
                    }
                    var assetError = ValidateProtectedAcAsset(asset, expectedVoltage);
                    if (assetError != null) return assetError;
                }
                else if (asset.TemplateId == "transformer")
                {
                    bool pvuBound = !string.IsNullOrWhiteSpace(
                        TopologyParamHelper.GetString(asset.Parameters, "pvuId"));
                    if (link.FeederBreaker == null)
                    {
                        var connError = ValidateBusAssetAcConnections(
                            project, bus, asset,
                            new[] { ("pri_a", "A"), ("pri_b", "B"), ("pri_c", "C") });
                        if (connError != null) return connError;
                    }
                    if (pvuBound)
                    {
                        var pvError = ValidateProtectedPvTransformer(project, bus, asset, expectedVoltage);
                        if (pvError != null) return pvError;
                    }
                    else
                    {
                        var xfError = ValidateProtectedGeneralTransformer(
                            project, bus, asset, expectedVoltage, link, ref protectedP, ref protectedQ);
                        if (xfError != null) return xfError;
                    }
                }
            }
            return null;
        }

        private static StsPortConnectionError? ValidateProtectedAcAsset(
            TopologyNode asset, double expectedVoltage)
        {
            double assetProfileV = TopologyParamHelper.GetDouble(asset.Parameters, "acVoltage", 0);
            if (Math.Abs(assetProfileV - expectedVoltage) > 1.0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                    $"受保护资产「{LoadLabel(asset)}」交流额定电压 {assetProfileV:0.##} V 与所在母线 {expectedVoltage:0.##} V 不一致");
            }
            if (asset.TemplateId == "pv_unit")
            {
                double unitPrimaryV = TopologyParamHelper.GetDouble(
                    asset.Parameters, "unitXfPrimaryV", assetProfileV);
                if (unitPrimaryV > 1 && Math.Abs(unitPrimaryV - expectedVoltage) > 1.0)
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                        $"受保护光伏单元「{LoadLabel(asset)}」内部箱变一次电压 {unitPrimaryV:0.##} V 与所在母线 {expectedVoltage:0.##} V 不一致");
                }
            }
            if (asset.TemplateId is "pcs" or "pv_pcs")
            {
                double rated = TopologyParamHelper.GetDouble(asset.Parameters, "pcsRatedPowerKw", 0);
                double max = TopologyParamHelper.GetDouble(asset.Parameters, "pcsMaxPowerKw", 0);
                double eff = TopologyParamHelper.GetDouble(asset.Parameters, "pcsEfficiency", 0.99);
                if (!double.IsFinite(rated) || rated <= 0 || !double.IsFinite(max) || max < rated
                    || !double.IsFinite(eff) || eff <= 0 || eff > 1)
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_CONFIG_INVALID",
                        $"受保护母线储能「{LoadLabel(asset)}」额定/最大功率或效率无效");
                }
            }
            return null;
        }

        private static StsPortConnectionError? ValidateProtectedGeneralTransformer(
            TopologyProject project,
            TopologyNode bus,
            TopologyNode transformer,
            double expectedVoltage,
            TopologyProtectedBusLink link,
            ref double protectedP,
            ref double protectedQ)
        {
            if (!string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(transformer.Parameters, "emuId"))
                || !string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(transformer.Parameters, "groupId")))
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                    $"受保护变压器「{LoadLabel(transformer)}」不能同时绑定站级 EMU 或分组；请作为独立受保护变压器支路使用");
            }
            double primaryV = TopologyParamHelper.GetDouble(transformer.Parameters, "primaryVoltage", 0);
            double secondaryV = TopologyParamHelper.GetDouble(transformer.Parameters, "secondaryVoltage", 0);
            double rated = TopologyParamHelper.GetDouble(transformer.Parameters, "ratedPowerKva", 0);
            double noLoad = TopologyParamHelper.GetDouble(transformer.Parameters, "noLoadLossW", 0);
            double loadLoss = TopologyParamHelper.GetDouble(transformer.Parameters, "loadLossW", 0);
            double impedance = TopologyParamHelper.GetDouble(transformer.Parameters, "impedancePercent", 0);
            if (!double.IsFinite(primaryV) || primaryV <= 1
                || !double.IsFinite(secondaryV) || secondaryV <= 1
                || primaryV <= secondaryV)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_CONFIG_INVALID",
                    $"受保护变压器「{LoadLabel(transformer)}」一次/二次电压无效（须一次电压大于二次电压）");
            }
            if (Math.Abs(primaryV - expectedVoltage) > 1.0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                    $"受保护变压器「{LoadLabel(transformer)}」一次电压 {primaryV:0.##} V 与母线「{BusLabel(bus)}」{expectedVoltage:0.##} V 不一致");
            }
            if (!double.IsFinite(rated) || rated <= 0
                || !double.IsFinite(noLoad) || noLoad < 0
                || !double.IsFinite(loadLoss) || loadLoss < 0
                || !double.IsFinite(impedance) || impedance < 0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_CONFIG_INVALID",
                    $"受保护变压器「{LoadLabel(transformer)}」额定容量、损耗或短路阻抗无效");
            }
            if (link.TransformerSecondary == null)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                    $"受保护变压器「{LoadLabel(transformer)}」缺少二次侧负载、PCS、光伏或二次母线");
            }
            return ValidateProtectedLevel(
                project, link.TransformerSecondary, secondaryV, ref protectedP, ref protectedQ);
        }

        private static StsPortConnectionError? ValidateTransformerDirectAssetConnections(
            TopologyProject project, TopologyNode transformer, TopologyNode asset)
        {
            var expectedPorts = ExpectedProtectedAssetPorts(asset);
            var byPhase = expectedPorts.ToDictionary(x => x.Phase, x => x.PortId, StringComparer.OrdinalIgnoreCase);
            foreach (var phase in new[] { "a", "b", "c" })
            {
                string transformerPort = $"sec_{phase}";
                if (!byPhase.TryGetValue(phase.ToUpperInvariant(), out var assetPort))
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                        $"受保护变压器「{LoadLabel(transformer)}」二次侧不能直接连接「{asset.Label}」");
                }
                bool connected = project.Edges.Any(e =>
                    (e.FromNodeId == transformer.Id && e.FromPortId == transformerPort
                     && e.ToNodeId == asset.Id && e.ToPortId == assetPort)
                    || (e.ToNodeId == transformer.Id && e.ToPortId == transformerPort
                        && e.FromNodeId == asset.Id && e.FromPortId == assetPort));
                if (!connected)
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_INCOMPLETE",
                        $"受保护变压器「{LoadLabel(transformer)}」二次侧 {phase.ToUpperInvariant()} 相必须按对应相接到「{LoadLabel(asset)}」的 {assetPort} 端口");
                }
            }
            return null;
        }

        private static StsPortConnectionError? ValidateProtectedPvTransformer(
            TopologyProject project,
            TopologyNode bus,
            TopologyNode xf,
            double expectedVoltage)
        {
            string pvuId = TopologyParamHelper.GetString(xf.Parameters, "pvuId");
            var group = TopologyValidator.ListPvBranches(project)
                .FirstOrDefault(g => g.Unit.Id == pvuId);
            var bound = TopologyValidator.TransformersOfPvu(project, pvuId);
            if (group.Unit == null || bound.Count != 1 || bound[0].Id != xf.Id)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                    $"受保护母线变压器「{LoadLabel(xf)}」必须唯一绑定一个含 pv_pcs 支路的光伏单元");
            }
            double primaryV = TopologyParamHelper.GetDouble(xf.Parameters, "primaryVoltage", 0);
            if (Math.Abs(primaryV - expectedVoltage) > 1.0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH",
                    $"保护母线光伏箱变「{LoadLabel(xf)}」一次电压 {primaryV:0.##} V 与所在母线 {expectedVoltage:0.##} V 不一致");
            }
            var secondaryBuses = DirectNeighbors(project, xf.Id)
                .Where(n => n.TemplateId == "ac_bus" && n.Id != bus.Id).ToList();
            if (secondaryBuses.Count == 0)
            {
                return new StsPortConnectionError("STS_OUTPUT_ASSET_INVALID",
                    $"保护母线光伏箱变「{LoadLabel(xf)}」缺少二次交流母线");
            }
            var allowedBranchIds = group.Branches.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var sec in secondaryBuses)
            {
                var neighbours = DirectNeighbors(project, sec.Id)
                    .Where(n => n.Id != xf.Id).ToList();
                if (neighbours.Count == 0
                    || neighbours.Any(n => n.TemplateId != "pv_pcs" || !allowedBranchIds.Contains(n.Id)))
                {
                    return new StsPortConnectionError("STS_OUTPUT_ASSET_UNSUPPORTED",
                        $"受保护母线「{BusLabel(bus)}」上的光伏箱变「{LoadLabel(xf)}」二次侧只能接该光伏单元的 pv_pcs 支路，不能混接负荷、储能、其它电源或电网");
                }
            }
            foreach (var branch in group.Branches)
            {
                var branchError = ValidateBranchAcConnections(project, secBus: secondaryBuses, branch);
                if (branchError != null) return branchError;
            }
            return null;
        }

        private static (string PortId, string Phase)[] ExpectedProtectedAssetPorts(TopologyNode asset)
        {
            return asset.TemplateId switch
            {
                "load" => new[] { ("a", "A"), ("b", "B"), ("c", "C") },
                "pcs" or "pv_unit" or "pv_pcs" => new[] { ("ac_a", "A"), ("ac_b", "B"), ("ac_c", "C") },
                "transformer" => new[] { ("pri_a", "A"), ("pri_b", "B"), ("pri_c", "C") },
                _ => Array.Empty<(string, string)>()
            };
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

        internal static List<TopologyNode> DirectNeighbors(TopologyProject project, string nodeId)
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
            double expectedVoltage,
            ref double protectedP,
            ref double protectedQ)
        {
            double ratedV = TopologyParamHelper.GetDouble(load.Parameters, "ratedVoltage", 0);
            if (ratedV > 1 && Math.Abs(ratedV - expectedVoltage) > 1.0)
            {
                return new StsPortConnectionError("STS_LOAD_VOLTAGE_MISMATCH",
                    $"受保护负载「{LoadLabel(load)}」额定电压 {ratedV:0.##} V 与所在受保护母线 {expectedVoltage:0.##} V 不匹配");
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

        private static string? ConnectedOtherPortId(TopologyProject project, string ownerId, string portId, string otherId)
        {
            foreach (var edge in project.Edges)
            {
                if (edge.FromNodeId == ownerId && edge.FromPortId == portId && edge.ToNodeId == otherId)
                    return edge.ToPortId;
                if (edge.ToNodeId == ownerId && edge.ToPortId == portId && edge.FromNodeId == otherId)
                    return edge.FromPortId;
            }
            return null;
        }

        internal static bool IsClosedAcBreaker(TopologyNode node) =>
            node.TemplateId == "ac_breaker" && TopologyParamHelper.GetBool(node.Parameters, "closed", true);

        private static string? OppositeBreakerPort(string breakerPort) => breakerPort switch
        {
            "a" => "a2", "b" => "b2", "c" => "c2",
            "a2" => "a", "b2" => "b", "c2" => "c",
            _ => null
        };

        /// <summary>
        /// 从 owner 的三个对应相端口出发，穿过同一台三相断路器到另一侧，返回同一台对端设备及其三相端口。
        /// 仅支持一台断路器串联，且进入断路器的三个端口必须同在上侧或同在下侧。
        /// </summary>
        internal static bool TryResolveBreakerGroupTarget(
            TopologyProject project,
            string ownerId,
            string[] ownerPortIds,
            TopologyNode breaker,
            out TopologyNode? target,
            out string[] targetPortIds,
            out string? error)
        {
            target = null;
            targetPortIds = new string[ownerPortIds.Length];
            error = null;
            bool? upperSide = null;
            for (int i = 0; i < ownerPortIds.Length; i++)
            {
                string? breakerPort = ConnectedOtherPortId(project, ownerId, ownerPortIds[i], breaker.Id);
                if (breakerPort == null)
                {
                    error = $"「{breaker.Label}」没有完整接到 {ownerPortIds[i]}";
                    return false;
                }
                bool isUpper = breakerPort.Length == 1;
                if (upperSide.HasValue && upperSide.Value != isUpper)
                {
                    error = $"「{breaker.Label}」三相接线不能一部分接上侧、一部分接下侧";
                    return false;
                }
                upperSide = isUpper;
                string? opposite = OppositeBreakerPort(breakerPort);
                if (opposite == null)
                {
                    error = $"「{breaker.Label}」端口 {breakerPort} 不属于可用三相进出线";
                    return false;
                }
                var exits = project.Edges.Where(e =>
                    (e.FromNodeId == breaker.Id && e.FromPortId == opposite)
                    || (e.ToNodeId == breaker.Id && e.ToPortId == opposite)).ToList();
                if (exits.Count != 1)
                {
                    error = $"「{breaker.Label}」{opposite} 侧没有唯一对端";
                    return false;
                }
                var exit = exits[0];
                string otherId = exit.FromNodeId == breaker.Id ? exit.ToNodeId : exit.FromNodeId;
                string otherPort = exit.FromNodeId == breaker.Id ? exit.ToPortId : exit.FromPortId;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other == null)
                {
                    error = $"「{breaker.Label}」对端节点 {otherId} 不存在";
                    return false;
                }
                if (target == null) target = other;
                else if (target.Id != other.Id)
                {
                    error = $"「{breaker.Label}」三相不能分别接向不同设备";
                    return false;
                }
                targetPortIds[i] = otherPort;
            }
            return true;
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
