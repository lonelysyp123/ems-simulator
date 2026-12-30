using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Web.Topology;

namespace EssSimulator.Tests.Topology;

public class StsTopologyIntegrationTests
{
    private static TopologyNode AddSts(
        TopologyProject project,
        string label = "STS 静态转换开关",
        string? id = null,
        Action<Dictionary<string, object?>>? customize = null)
    {
        var node = new TopologyNode
        {
            Id = id ?? "sts-" + Guid.NewGuid().ToString("N")[..6],
            TemplateId = "sts",
            Label = label,
            X = 720,
            Y = 560
        };
        var tpl = TopologyTemplates.Get("sts")!;
        foreach (var kv in tpl.DefaultParameters)
            node.Parameters[kv.Key] = kv.Value;
        node.Parameters["name"] = label;
        node.Parameters["voltageProfileId"] = StsVoltageProfileCatalog.Mv35kId;
        node.Parameters["sourceABusId"] = RuntimeBusIds.Station35Mains;
        node.Parameters["sourceBBusId"] = RuntimeBusIds.Station35;
        node.Parameters["protectedLoadActivePowerKw"] = 600d;
        node.Parameters["protectedLoadReactivePowerKvar"] = 100d;
        node.Parameters["ratedCurrentA"] = 1000d;
        node.Parameters["ratedConductionLossKw"] = 2.5d;
        node.Parameters["preferredSource"] = "A";
        node.Parameters["autoTransferEnabled"] = true;
        node.Parameters["autoRetransferEnabled"] = false;
        node.Parameters["autoRetransferDelaySec"] = 15d;
        customize?.Invoke(node.Parameters);
        project.Nodes.Add(node);
        return node;
    }

    [Fact]
    public void Template_HasTwoAcInputGroupsAndProtectedLoadOutputPorts_WithLegacyBusSelectors()
    {
        var tpl = TopologyTemplates.Get("sts");
        Assert.NotNull(tpl);
        Assert.Equal("静态转换开关（STS）", tpl!.Name);
        Assert.Equal("开关", tpl.Category);
        Assert.False(tpl.IsVoltageSource);
        Assert.False(tpl.IsVirtual);
        Assert.Equal(9, tpl.Ports.Count);
        Assert.Equal(new[] { "a_in_a", "a_in_b", "a_in_c" },
            tpl.Ports.Where(p => p.Id.StartsWith("a_in_")).Select(p => p.Id).ToArray());
        Assert.Equal(new[] { "b_in_a", "b_in_b", "b_in_c" },
            tpl.Ports.Where(p => p.Id.StartsWith("b_in_")).Select(p => p.Id).ToArray());
        Assert.Equal(new[] { "out_a", "out_b", "out_c" },
            tpl.Ports.Where(p => p.Id.StartsWith("out_")).Select(p => p.Id).ToArray());
        Assert.All(tpl.Ports, p => Assert.Equal("ac_phase", p.Kind));
        Assert.All(tpl.Ports.Where(p => p.Id.StartsWith("out_")), p => Assert.Equal("bottom", p.Side));
        Assert.All(tpl.Ports.Where(p => !p.Id.StartsWith("out_")), p => Assert.Equal("top", p.Side));
        Assert.All(new[] { "sourceABusId", "sourceBBusId" },
            key => Assert.Contains(tpl.Parameters, p => p.Key == key && p.Type == "bus_select"));
        Assert.Contains(tpl.Parameters, p => p.Key == "voltageProfileId" && p.Type == "select");
        Assert.Equal(StsVoltageProfileCatalog.Mv35kId, TopologyParamHelper.GetString(tpl.DefaultParameters, "voltageProfileId"));
        Assert.Equal(1000d, TopologyParamHelper.GetDouble(tpl.DefaultParameters, "ratedCurrentA"));
    }

    [Fact]
    public void Valid35kSts_SavesAndConvertsToOverlayWithAllParameters()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var node = AddSts(project, customize: p =>
        {
            p["name"] = "1# 关键负荷 STS";
            p["preferredSource"] = "B";
            p["autoRetransferEnabled"] = true;
            p["autoRetransferDelaySec"] = 12d;
        });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        Assert.NotNull(overlay);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal("sts1", branch.Id);
        Assert.Equal(node.Id, branch.TopologyNodeId);
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
        Assert.Equal(100, branch.ProtectedLoadReactivePowerKvar);
        Assert.Equal("1# 关键负荷 STS", branch.Device.Name);
        Assert.Equal(StsVoltageProfileCatalog.Mv35kId, branch.Device.VoltageProfileId);
        Assert.Equal(1000, branch.Device.RatedCurrentA);
        Assert.Equal(2.5, branch.Device.RatedConductionLossKw);
        Assert.Equal(StsSourceId.B, branch.Device.PreferredSource);
        Assert.True(branch.Device.AutoTransferEnabled);
        Assert.True(branch.Device.AutoRetransferEnabled);
        Assert.Equal(12, branch.Device.AutoRetransferDelaySec);
        Assert.Contains(overlay.Notes, n => n.Contains("1# 关键负荷 STS") && n.Contains("BUS_35_MAINS"));
        Assert.Contains(node.Id, project.Nodes.Select(n => n.Id));
    }

    [Fact]
    public void MultipleSts_BecomeOrderedBranchIdsAndBusOptionsListMainsAndStationBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        AddSts(project, label: "下游 STS", id: "z-down");
        AddSts(project, label: "上游 STS", id: "a-up");
        project.Nodes.Single(n => n.Id == "z-down").Y = 700;
        project.Nodes.Single(n => n.Id == "a-up").Y = 500;

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(new[] { "sts1", "sts2" }, overlay!.StsBranches.Select(b => b.Id).ToArray());
        Assert.Equal("上游 STS", overlay.StsBranches[0].Device.Name);
        Assert.Equal("下游 STS", overlay.StsBranches[1].Device.Name);
        Assert.Equal(RuntimeBusIds.Station35Mains, overlay.StsBranches[0].SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, overlay.StsBranches[0].SourceBBusId);
        // 把 A 改成实际 BUS_35 后和 B 相同，应被拒绝。
        project.Nodes.Single(n => n.Id == "a-up").Parameters["sourceABusId"] = RuntimeBusIds.Station35;
        var invalid = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(invalid.Ok);
        Assert.Equal("STS_SOURCE_SAME", invalid.Code);

        var options = TopologyBusOptions.Build(project);
        Assert.Contains(options, o => o.Id == RuntimeBusIds.Station35Mains && o.NominalLineVoltageV == 35000);
        Assert.Contains(options, o => o.Id == RuntimeBusIds.Station35);
    }

    [Theory]
    [InlineData("voltageProfileId", "unknown", "STS_VOLTAGE_PROFILE")]
    [InlineData("voltageProfileId", "lv-690", "STS_SOURCE_VOLTAGE_MISMATCH")]
    [InlineData("sourceABusId", "", "STS_SOURCE_MISSING")]
    [InlineData("sourceABusId", "BUS_GRID", "STS_SOURCE_A_UNSUPPORTED")]
    [InlineData("sourceBBusId", "BUS_35_MAINS", "STS_SOURCE_SAME")]
    [InlineData("sourceBBusId", "BUS_NOT_FOUND", "STS_SOURCE_B_UNSUPPORTED")]
    [InlineData("protectedLoadActivePowerKw", -1d, "STS_LOAD_INVALID")]
    [InlineData("ratedCurrentA", 0d, "STS_CONFIG_INVALID")]
    public void InvalidStsSettings_AreRejectedAtSaveAndNotConverted(
        string key, object value, string expectedCode)
    {
        var project = TopologyScaffold.BuildRadial(1);
        AddSts(project, customize: p => p[key] = value);

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal(expectedCode, validation.Code);
        var (overlay, convert) = TopologyRuntimeConverter.Convert(project);
        Assert.Null(overlay);
        Assert.False(convert.Ok);
        Assert.Equal(expectedCode, convert.Code);
    }

    [Fact]
    public void ProjectsWithoutSts_ProduceNoStsBranches()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Empty(overlay!.StsBranches);
    }

    [Fact]
    public void BusOptions_UseDeclaredBusNominalVoltage_InsteadOfHardcoded35kOr690()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var mapping = TopologyElectricalMapper.Map(project);
        var stationNodeId = mapping.BusRuntimeIds.Single(kv => kv.Value == RuntimeBusIds.Station35).Key;
        project.Nodes.Single(n => n.Id == stationNodeId).Parameters["nominalVoltage"] = 400d;

        var options = TopologyBusOptions.Build(project);
        Assert.Equal(400d, options.Single(o => o.Id == RuntimeBusIds.Station35).NominalLineVoltageV);
        Assert.Equal(400d, options.Single(o => o.Id == RuntimeBusIds.Station35Mains).NominalLineVoltageV);
    }

    [Fact]
    public void ConvertedOverlayConfig_AttachesRealRuntimeBranchAndKeepsDieselBPermissionClosed()
    {
        var project = TopologyScaffold.BuildRadial(1);
        AddSts(project, label: "关键负荷 STS");
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Message);

        var cfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig() },
            StsBranches = overlay!.StsBranches,
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "孤岛柴发",
                RatedPowerKw = 1000,
                RatedPowerFactor = 0.8,
                EnableIslandMode = true
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg, new PcsPhysicalConfig(), new TransformerConfig(), new UnitTransformerConfig(),
            new LoadConfig(), new PccConfig(), new MeterConfig());
        SimulatorHost.Instance.Register("ess", ess);

        var branch = Assert.Single(ess.StsBranches);
        Assert.Equal("sts1", branch.BranchId);
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        var snapshot = branch.GetSnapshot();
        Assert.Equal(StsVoltageProfileCatalog.Mv35kId, branch.Device.Profile.Id);
        Assert.False(snapshot.Device.SourceB.CanAcceptLoad);
        Assert.False(snapshot.Device.SourceA.CanAcceptLoad);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
    }

    private static (TopologyNode Sts, TopologyNode Load, TopologyNode Bus) AddPortWiredSts(
        TopologyProject project, string label = "端口接线STS")
    {
        var mapping = TopologyElectricalMapper.Map(project);
        string busId = mapping.BusRuntimeIds.Single(kv => kv.Value == RuntimeBusIds.Station35).Key;
        var bus = project.Nodes.Single(n => n.Id == busId);
        var sts = AddSts(project, label: label, customize: p =>
        {
            // 端口接线模式的 A/B/负载必须来自连线和 load 节点，不受旧属性值占位影响。
            p["sourceABusId"] = "";
            p["sourceBBusId"] = "";
            p["protectedLoadActivePowerKw"] = 0d;
            p["protectedLoadReactivePowerKvar"] = 0d;
        });
        var load = new TopologyNode
        {
            Id = "load-" + sts.Id,
            TemplateId = "load",
            Label = "关键受保护负荷",
            X = 820,
            Y = 700
        };
        foreach (var kv in TopologyTemplates.Get("load")!.DefaultParameters)
            load.Parameters[kv.Key] = kv.Value;
        load.Parameters["name"] = "关键受保护负荷";
        load.Parameters["ratedVoltage"] = 35000d;
        load.Parameters["activePowerKw"] = -600d;
        load.Parameters["reactivePowerKvar"] = 100d;
        project.Nodes.Add(load);

        void Wire(string fromNode, string fromPort, string toNode, string toPort) =>
            project.Edges.Add(new TopologyEdge
            {
                Id = Guid.NewGuid().ToString("N"),
                FromNodeId = fromNode, FromPortId = fromPort,
                ToNodeId = toNode, ToPortId = toPort
            });
        foreach (var phase in new[] { "a", "b", "c" })
        {
            Wire(sts.Id, $"a_in_{phase}", bus.Id, $"{phase}2");
            Wire(sts.Id, $"b_in_{phase}", bus.Id, $"{phase}2");
            Wire(sts.Id, $"out_{phase}", load.Id, phase);
        }
        return (sts, load, bus);
    }

    [Fact]
    public void PortWired35kSts_ResolvesSourcesAndProtectedLoadFromConnections()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, load, _) = AddPortWiredSts(project);

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        Assert.NotEmpty(project.Edges.Where(e => e.FromNodeId == sts.Id));

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        // 主接线卡片按拓扑节点 Id 关联运行时支路快照。
        Assert.Equal(sts.Id, branch.TopologyNodeId);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
        Assert.Equal(100, branch.ProtectedLoadReactivePowerKvar);
        // STS 输出端口连接的 load 归入受保护负载，不能再进入站用基础负荷造成双重计量。
        Assert.Equal(0, overlay.Load!.ActivePowerPlan);
        Assert.Equal(0, overlay.Load.ReactivePowerPlan);
        Assert.Contains(overlay.Notes, n => n.Contains("A=BUS_35_MAINS") && n.Contains("B=BUS_35"));
        Assert.Equal(-600, TopologyParamHelper.GetDouble(load.Parameters, "activePowerKw", 0));
    }

    [Fact]
    public void PortWiredSts_InvalidConnectionOrProtectedLoadIsRejectedAtSave()
    {
        var incomplete = TopologyScaffold.BuildRadial(1);
        AddPortWiredSts(incomplete);
        incomplete.Edges.RemoveAll(e => e.FromPortId == "b_in_c" && e.ToNodeId != null && e.FromPortId != null);
        var missing = TopologyValidator.ValidateProjectForSave(incomplete);
        Assert.False(missing.Ok);
        Assert.Equal("STS_PORT_INCOMPLETE", missing.Code);

        var badLoad = TopologyScaffold.BuildRadial(1);
        var (_, load, _) = AddPortWiredSts(badLoad);
        load.Parameters["activePowerKw"] = 20d;
        var invalidLoad = TopologyValidator.ValidateProjectForSave(badLoad);
        Assert.False(invalidLoad.Ok);
        Assert.Equal("STS_LOAD_INVALID", invalidLoad.Code);

        var badVoltage = TopologyScaffold.BuildRadial(1);
        var (_, load2, _) = AddPortWiredSts(badVoltage);
        load2.Parameters["ratedVoltage"] = 690d;
        var voltage = TopologyValidator.ValidateProjectForSave(badVoltage);
        Assert.False(voltage.Ok);
        Assert.Equal("STS_LOAD_VOLTAGE_MISMATCH", voltage.Code);
    }

    private static TopologyNode AddDirectDieselToSts(
        TopologyProject project, TopologyNode sts, string inputSide, double ratedKw = 800, double voltage = 35000)
    {
        string portPrefix = inputSide == "A" ? "a_in_" : "b_in_";
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith(portPrefix, StringComparison.Ordinal));
        var diesel = new TopologyNode
        {
            Id = $"dg-direct-{inputSide.ToLowerInvariant()}",
            TemplateId = TopologyTemplates.DieselGeneratorId,
            Label = $"直连{inputSide}路柴发",
            X = 980,
            Y = 560
        };
        foreach (var kv in TopologyTemplates.Get(TopologyTemplates.DieselGeneratorId)!.DefaultParameters)
            diesel.Parameters[kv.Key] = kv.Value;
        diesel.Parameters["name"] = $"直连{inputSide}路柴发";
        diesel.Parameters["ratedPowerKw"] = ratedKw;
        diesel.Parameters["acNominalLineVoltageV"] = voltage;
        project.Nodes.Add(diesel);
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"dg-direct-{phase}",
                FromNodeId = diesel.Id,
                FromPortId = $"ac_{phase}",
                ToNodeId = sts.Id,
                ToPortId = $"{portPrefix}{phase}"
            });
        }
        return diesel;
    }

    private static TopologyNode AddDirectDieselToStsB(
        TopologyProject project, TopologyNode sts, double ratedKw = 800, double voltage = 35000) =>
        AddDirectDieselToSts(project, sts, "B", ratedKw, voltage);

    private static TopologyNode AddDirectDieselToStsA(
        TopologyProject project, TopologyNode sts, double ratedKw = 800, double voltage = 35000) =>
        AddDirectDieselToSts(project, sts, "A", ratedKw, voltage);

    [Fact]
    public void DieselDirectlyWiredTo35kStsBInput_ResolvesAsStation35WithoutPhysicalBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        var diesel = AddDirectDieselToStsB(project, sts, ratedKw: 800);

        // 柴发不再接任何 ac_bus，仅通过 ac_a/b/c ↔ b_in_a/b_in_b/b_in_c 直连 STS B 路。
        Assert.DoesNotContain(project.Edges, e =>
            (e.FromNodeId == diesel.Id || e.ToNodeId == diesel.Id)
            && project.Nodes.FirstOrDefault(n => n.Id == (e.FromNodeId == diesel.Id ? e.ToNodeId : e.FromNodeId))?.TemplateId == "ac_bus");

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        Assert.Equal("直连B路柴发", overlay.DieselGenerator!.Name);
        Assert.Equal(RuntimeBusIds.Station35, overlay.DieselGenerator.HostBusId);
        Assert.Equal(800, overlay.DieselGenerator.RatedPowerKw);
        Assert.Equal(35000, overlay.DieselGenerator.AcNominalLineVoltageV);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
    }

    [Fact]
    public void DieselDirectlyWiredTo35kStsAInput_UsesDedicatedMainsSourceZone()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, stationBus) = AddPortWiredSts(project);
        var diesel = AddDirectDieselToStsA(project, sts, ratedKw: 800);
        diesel.Parameters["enableIslandMode"] = true;

        Assert.DoesNotContain(project.Edges, e =>
            (e.FromNodeId == diesel.Id || e.ToNodeId == diesel.Id)
            && project.Nodes.FirstOrDefault(n => n.Id == (e.FromNodeId == diesel.Id ? e.ToNodeId : e.FromNodeId))?.TemplateId == "ac_bus");
        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        // A 路直连柴发独占 Mains 电源分区；B 路仍是实际站用 BUS_35，两者不冲突。
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        Assert.Equal(RuntimeBusIds.Station35Mains, overlay.DieselGenerator!.HostBusId);
        Assert.Equal("直连A路柴发", overlay.DieselGenerator.Name);
        Assert.Equal(800, overlay.DieselGenerator.RatedPowerKw);
        Assert.Equal(stationBus.Id, project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyElectricalMapper.Map(project).BusRuntimeIds[n.Id] == RuntimeBusIds.Station35).Id);
    }

    [Fact]
    public void DieselDirectToStsA_IsRejectedUntilSelfVoltageIsEnabled_AndRequires35kProfile()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        var diesel = AddDirectDieselToStsA(project, sts);
        Assert.False(TopologyParamHelper.GetBool(diesel.Parameters, "enableIslandMode"));

        var missingSelfVoltage = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(missingSelfVoltage.Ok);
        Assert.Equal("DIESEL_DIRECT_A_ISLAND_MODE_REQUIRED", missingSelfVoltage.Code);
        Assert.Contains(diesel.Id, missingSelfVoltage.ProblemNodeIds);

        diesel.Parameters["enableIslandMode"] = true;
        var enabled = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(enabled.Ok, enabled.Code + ": " + enabled.Message);

        var wrongProfile = TopologyScaffold.BuildRadial(1);
        var (wrongSts, _, _) = AddPortWiredSts(wrongProfile);
        var wrongDiesel = AddDirectDieselToStsA(wrongProfile, wrongSts);
        wrongDiesel.Parameters["enableIslandMode"] = true;
        wrongSts.Parameters["voltageProfileId"] = StsVoltageProfileCatalog.Lv690Id;
        var profileResult = TopologyValidator.ValidateDieselGeneratorNodes(wrongProfile);
        Assert.NotNull(profileResult);
        Assert.Equal("DIESEL_STS_PROFILE_UNSUPPORTED", profileResult!.Code);
        Assert.Contains(wrongSts.Id, profileResult.ProblemNodeIds);
    }

    [Fact]
    public void DieselDirectToStsB_InvalidPhasesOrVoltageStillRejected()
    {
        var incomplete = TopologyScaffold.BuildRadial(1);
        var (stsIncomplete, _, _) = AddPortWiredSts(incomplete);
        AddDirectDieselToStsB(incomplete, stsIncomplete);
        incomplete.Edges.RemoveAll(e => e.FromPortId == "ac_c");
        var missing = TopologyValidator.ValidateProjectForSave(incomplete);
        Assert.False(missing.Ok);
        Assert.Equal("DIESEL_BUS35_ONLY", missing.Code);

        var wrongVoltage = TopologyScaffold.BuildRadial(1);
        var (stsWrong, _, _) = AddPortWiredSts(wrongVoltage);
        AddDirectDieselToStsB(wrongVoltage, stsWrong, voltage: 10000);
        var mismatch = TopologyValidator.ValidateProjectForSave(wrongVoltage);
        Assert.False(mismatch.Ok);
        Assert.Equal("DIESEL_BUS_MISMATCH", mismatch.Code);

        var wrongFrequency = TopologyScaffold.BuildRadial(1);
        var (stsFrequency, _, _) = AddPortWiredSts(wrongFrequency);
        var dieselFrequency = AddDirectDieselToStsB(wrongFrequency, stsFrequency);
        dieselFrequency.Parameters["frequencyNominalHz"] = 60d;
        var frequency = TopologyValidator.ValidateProjectForSave(wrongFrequency);
        Assert.False(frequency.Ok);
        Assert.Equal("DIESEL_FREQUENCY_MISMATCH", frequency.Code);
    }

    private static (TopologyNode Bus, TopologyNode Load1, TopologyNode Load2) AddProtectedBus(
        TopologyProject project, TopologyNode sts, TopologyNode directLoad)
    {
        project.Edges.RemoveAll(e => e.FromNodeId == directLoad.Id || e.ToNodeId == directLoad.Id);
        project.Nodes.Remove(directLoad);

        var bus = new TopologyNode
        {
            Id = "protected-bus",
            TemplateId = "ac_bus",
            Label = "关键负荷保护母线",
            X = 980,
            Y = 680
        };
        foreach (var kv in TopologyTemplates.Get("ac_bus")!.DefaultParameters)
            bus.Parameters[kv.Key] = kv.Value;
        bus.Parameters["nominalVoltage"] = 35000d;
        bus.Parameters["name"] = "关键负荷保护母线";
        project.Nodes.Add(bus);

        TopologyNode MakeLoad(string id, string label, double activeKw, double reactiveKvar)
        {
            var load = new TopologyNode
            {
                Id = id,
                TemplateId = "load",
                Label = label,
                X = 1040,
                Y = 780
            };
            foreach (var kv in TopologyTemplates.Get("load")!.DefaultParameters)
                load.Parameters[kv.Key] = kv.Value;
            load.Parameters["name"] = label;
            load.Parameters["ratedVoltage"] = 35000d;
            load.Parameters["activePowerKw"] = activeKw;
            load.Parameters["reactivePowerKvar"] = reactiveKvar;
            project.Nodes.Add(load);
            return load;
        }
        var load1 = MakeLoad("protected-load-1", "关键照明负载", -320d, 40d);
        var load2 = MakeLoad("protected-load-2", "控制电源负载", -280d, 30d);

        void Wire(string id, string fromNode, string fromPort, string toNode, string toPort) =>
            project.Edges.Add(new TopologyEdge
            {
                Id = id,
                FromNodeId = fromNode,
                FromPortId = fromPort,
                ToNodeId = toNode,
                ToPortId = toPort
            });
        foreach (var phase in new[] { "a", "b", "c" })
        {
            // STS 输出送到专用受保护母线上侧三相入口。
            Wire($"sts-protected-{phase}", sts.Id, $"out_{phase}", bus.Id, phase);
            // 下游负载挂保护母线下侧。
            Wire($"load1-protected-{phase}", load1.Id, phase, bus.Id, $"{phase}2");
            Wire($"load2-protected-{phase}", load2.Id, phase, bus.Id, $"{phase}2");
        }
        return (bus, load1, load2);
    }

    [Fact]
    public void StsOutputToDedicatedProtectedBus_AggregatesDownstreamLoadsAndExcludesThemFromStationLoad()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, directLoad, _) = AddPortWiredSts(project);
        var (bus, _, _) = AddProtectedBus(project, sts, directLoad);

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
        Assert.Equal(70, branch.ProtectedLoadReactivePowerKvar);
        Assert.Equal(0, overlay.Load!.ActivePowerPlan);
        Assert.Equal(0, overlay.Load.ReactivePowerPlan);
        Assert.Contains(overlay.Notes, n => n.Contains("受保护负载 600 kW"));
        // 保护母线不能作为新的站用运行时母线混入径向映射。
        Assert.DoesNotContain(bus.Id, TopologyElectricalMapper.Map(project).BusRuntimeIds.Keys);
    }

    [Fact]
    public void StsOutputToEmptyProtectedBus_IsAllowedAsZeroProtectedLoad()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, directLoad, _) = AddPortWiredSts(project);
        var (bus, load1, load2) = AddProtectedBus(project, sts, directLoad);
        project.Edges.RemoveAll(e => e.FromNodeId == load1.Id || e.FromNodeId == load2.Id);
        project.Nodes.Remove(load1);
        project.Nodes.Remove(load2);

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(0, branch.ProtectedLoadActivePowerKw);
        Assert.Equal(0, branch.ProtectedLoadReactivePowerKvar);
        Assert.DoesNotContain(bus.Id, TopologyElectricalMapper.Map(project).BusRuntimeIds.Keys);
    }

    [Fact]
    public void ProtectedOutputBus_RejectsExtraConnectionsAndIncompleteDownstreamLoad()
    {
        var sharedProject = TopologyScaffold.BuildRadial(1);
        var (stsShared, directLoadShared, stationBus) = AddPortWiredSts(sharedProject);
        var (protectedBus, _, _) = AddProtectedBus(sharedProject, stsShared, directLoadShared);
        sharedProject.Edges.Add(new TopologyEdge
        {
            Id = "protected-bus-extra-tie",
            FromNodeId = protectedBus.Id,
            FromPortId = "a2",
            ToNodeId = stationBus.Id,
            ToPortId = "a2"
        });
        var shared = TopologyValidator.ValidateProjectForSave(sharedProject);
        Assert.False(shared.Ok);
        Assert.Equal("STS_OUTPUT_BUS_SHARED", shared.Code);

        var incompleteProject = TopologyScaffold.BuildRadial(1);
        var (stsIncomplete, directLoadIncomplete, _) = AddPortWiredSts(incompleteProject);
        var (_, load1, _) = AddProtectedBus(incompleteProject, stsIncomplete, directLoadIncomplete);
        incompleteProject.Edges.RemoveAll(e => e.FromNodeId == load1.Id && e.FromPortId == "c");
        var incomplete = TopologyValidator.ValidateProjectForSave(incompleteProject);
        Assert.False(incomplete.Ok);
        Assert.Equal("STS_LOAD_EXTRA_CONNECTION", incomplete.Code);
    }

    [Fact]
    public void ProtectedOutputBus_AllowsPvPcsAndLoadsTogether_AndBuildsRealOutputNetworkConfig()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, directLoad, _) = AddPortWiredSts(project);
        var (bus, _, _) = AddProtectedBus(project, sts, directLoad);

        var pcs = new TopologyNode
        {
            Id = "protected-pcs", TemplateId = "pcs", Label = "保护母线储能PCS",
            X = 1040, Y = 760
        };
        foreach (var kv in TopologyTemplates.Get("pcs")!.DefaultParameters)
            pcs.Parameters[kv.Key] = kv.Value;
        pcs.Parameters["name"] = "保护母线储能PCS";
        pcs.Parameters["acVoltage"] = 35000d;
        pcs.Parameters["pcsRatedPowerKw"] = 800d;
        pcs.Parameters["pcsMaxPowerKw"] = 880d;
        pcs.Parameters["pcsEfficiency"] = 0.985d;
        pcs.Parameters["allowGridForming"] = true;
        project.Nodes.Add(pcs);

        var pv = new TopologyNode
        {
            Id = "protected-pv", TemplateId = "pv_unit", Label = "保护母线光伏",
            X = 1080, Y = 760
        };
        foreach (var kv in TopologyTemplates.Get("pv_unit")!.DefaultParameters)
            pv.Parameters[kv.Key] = kv.Value;
        pv.Parameters["name"] = "保护母线光伏";
        pv.Parameters["acVoltage"] = 35000d;
        project.Nodes.Add(pv);

        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"pcs-protected-{phase}", FromNodeId = pcs.Id, FromPortId = $"ac_{phase}",
                ToNodeId = bus.Id, ToPortId = $"{phase}2"
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"pv-protected-{phase}", FromNodeId = pv.Id, FromPortId = $"ac_{phase}",
                ToNodeId = bus.Id, ToPortId = $"{phase}2"
            });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        Assert.NotNull(overlay);
        Assert.True(overlay!.HasStsProtectedOutputNetworks);
        var branch = Assert.Single(overlay.StsBranches);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(branch.OutputNetwork);
        Assert.Equal("protected-bus", output.BusId);
        Assert.Equal(2, output.Loads.Count);
        Assert.Equal(600, output.Loads.Sum(l => l.ActivePowerKw));
        var pvCfg = Assert.Single(output.PvUnits);
        Assert.Equal("保护母线光伏", pvCfg.Name);
        Assert.Equal(pv.Id, pvCfg.Id);
        var storage = Assert.Single(output.Storages);
        Assert.Equal("保护母线储能PCS", storage.Name);
        Assert.Equal(800, storage.RatedPowerKw);
        Assert.Equal(880, storage.MaxPowerKw);
        Assert.Equal(0.985, storage.Efficiency);
        Assert.True(storage.RatedEnergyKwh > 0);
        Assert.True(storage.InitialSoc > 0 && storage.InitialSoc <= 1);
        Assert.True(storage.GridFormingEnabled);
        Assert.True(storage.MaxChargePowerKw > 0 && storage.MaxDischargePowerKw > 0);
        Assert.Contains(overlay.Notes, n => n.Contains("受保护输出网络") && n.Contains("光伏 1") && n.Contains("储能 1"));
    }

    [Fact]
    public void ProtectedOutputBus_AllowsModernPvuBehindDedicatedBoxTransformer()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, directLoad, _) = AddPortWiredSts(project);
        var (bus, _, _) = AddProtectedBus(project, sts, directLoad);

        var pvu = new TopologyNode { Id = "protected-pvu", TemplateId = "pvu", X = 1080, Y = 760 };
        foreach (var kv in TopologyTemplates.Get("pvu")!.DefaultParameters)
            pvu.Parameters[kv.Key] = kv.Value;
        pvu.Parameters["name"] = "保护母线光伏单元";
        project.Nodes.Add(pvu);

        var xf = new TopologyNode { Id = "protected-pv-xf", TemplateId = "transformer", Label = "保护光伏箱变", X = 1040, Y = 700 };
        foreach (var kv in TopologyTemplates.Get("transformer")!.DefaultParameters)
            xf.Parameters[kv.Key] = kv.Value;
        xf.Parameters["name"] = "保护光伏箱变";
        xf.Parameters["primaryVoltage"] = 35000d;
        xf.Parameters["secondaryVoltage"] = 690d;
        xf.Parameters["ratedPowerKva"] = 1600d;
        xf.Parameters["pvuId"] = pvu.Id;
        project.Nodes.Add(xf);

        var pvBus = new TopologyNode { Id = "protected-pv-bus690", TemplateId = "ac_bus", Label = "保护光伏690母线", X = 1040, Y = 740 };
        foreach (var kv in TopologyTemplates.Get("ac_bus")!.DefaultParameters)
            pvBus.Parameters[kv.Key] = kv.Value;
        pvBus.Parameters["name"] = "保护光伏690母线";
        pvBus.Parameters["nominalVoltage"] = 690d;
        project.Nodes.Add(pvBus);

        var pvPcs = new TopologyNode { Id = "protected-pv-pcs", TemplateId = "pv_pcs", Label = "保护光伏PCS支路", X = 1080, Y = 780 };
        foreach (var kv in TopologyTemplates.Get("pv_pcs")!.DefaultParameters)
            pvPcs.Parameters[kv.Key] = kv.Value;
        pvPcs.Parameters["name"] = "保护光伏PCS支路";
        pvPcs.Parameters["pvuId"] = pvu.Id;
        pvPcs.Parameters["acVoltage"] = 690d;
        pvPcs.Parameters["pcsRatedPowerKw"] = 320d;
        pvPcs.Parameters["pcsMaxPowerKw"] = 352d;
        project.Nodes.Add(pvPcs);

        var pvArray = new TopologyNode { Id = "protected-pv-array", TemplateId = "pv_array", Label = "保护光伏方阵", X = 1080, Y = 840 };
        foreach (var kv in TopologyTemplates.Get("pv_array")!.DefaultParameters)
            pvArray.Parameters[kv.Key] = kv.Value;
        pvArray.Parameters["name"] = "保护光伏方阵";
        project.Nodes.Add(pvArray);

        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"pvxf-pri-{phase}", FromNodeId = bus.Id, FromPortId = $"{phase}2",
                ToNodeId = xf.Id, ToPortId = $"pri_{phase}"
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"pvxf-sec-{phase}", FromNodeId = xf.Id, FromPortId = $"sec_{phase}",
                ToNodeId = pvBus.Id, ToPortId = phase
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"pvpv-ac-{phase}", FromNodeId = pvPcs.Id, FromPortId = $"ac_{phase}",
                ToNodeId = pvBus.Id, ToPortId = $"{phase}2"
            });
        }
        project.Edges.Add(new TopologyEdge { Id = "pvpv-dc-pos", FromNodeId = pvPcs.Id, FromPortId = "dc_pos", ToNodeId = pvArray.Id, ToPortId = "dc_pos" });
        project.Edges.Add(new TopologyEdge { Id = "pvpv-dc-neg", FromNodeId = pvPcs.Id, FromPortId = "dc_neg", ToNodeId = pvArray.Id, ToPortId = "dc_neg" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        Assert.NotNull(overlay);
        var branch = Assert.Single(overlay!.StsBranches);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(branch.OutputNetwork);
        var pv = Assert.Single(output.PvUnits);
        Assert.Equal(pvu.Id, pv.Id);
        Assert.Equal("保护母线光伏单元", pv.Name);
        Assert.Equal(1, pv.Unit.InverterCount);
        Assert.Equal(320, pv.Unit.InverterRatedPowerKw);
        Assert.Equal(35000, pv.Unit.UnitXfPrimaryV);
        Assert.Equal(690, pv.Unit.UnitXfSecondaryV);
        // 折叠后的光伏单元不再作为站级 PvUnits 重复接入 BUS_35。
        Assert.DoesNotContain(overlay.PvUnits, u => u.Name == "保护母线光伏单元");
    }
}
