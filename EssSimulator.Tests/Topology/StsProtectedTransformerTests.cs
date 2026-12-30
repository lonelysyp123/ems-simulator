using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Web.Topology;

namespace EssSimulator.Tests.Topology;

public class StsProtectedTransformerTests
{
    private static TopologyNode AddNode(
        TopologyProject project, string id, string templateId, string label, double x, double y)
    {
        var node = new TopologyNode { Id = id, TemplateId = templateId, Label = label, X = x, Y = y };
        foreach (var kv in TopologyTemplates.Get(templateId)!.DefaultParameters)
            node.Parameters[kv.Key] = kv.Value;
        project.Nodes.Add(node);
        return node;
    }

    private static (TopologyNode Sts, TopologyNode ProtectedBus) AddProtectedOutputSts(
        TopologyProject project)
    {
        var stationBus = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var sts = AddNode(project, "sts1", "sts", "35kV STS", 760, 320);
        sts.Parameters["voltageProfileId"] = StsVoltageProfileCatalog.Mv35kId;
        var bus = AddNode(project, "protected-bus", "ac_bus", "受保护35kV母线", 900, 500);
        bus.Parameters["nominalVoltage"] = 35000d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"sts-a-{phase}", FromNodeId = sts.Id, FromPortId = $"a_in_{phase}",
                ToNodeId = stationBus.Id, ToPortId = $"{phase}2"
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"sts-b-{phase}", FromNodeId = sts.Id, FromPortId = $"b_in_{phase}",
                ToNodeId = stationBus.Id, ToPortId = $"{phase}2"
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"sts-out-{phase}", FromNodeId = sts.Id, FromPortId = $"out_{phase}",
                ToNodeId = bus.Id, ToPortId = phase
            });
        }
        return (sts, bus);
    }

    private static TopologyNode AddStsWithStationInputs(TopologyProject project)
    {
        var stationBus = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var sts = AddNode(project, "sts1", "sts", "35kV STS", 760, 320);
        sts.Parameters["voltageProfileId"] = StsVoltageProfileCatalog.Mv35kId;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"sts-a-{phase}", FromNodeId = sts.Id, FromPortId = $"a_in_{phase}",
                ToNodeId = stationBus.Id, ToPortId = $"{phase}2"
            });
            project.Edges.Add(new TopologyEdge
            {
                Id = $"sts-b-{phase}", FromNodeId = sts.Id, FromPortId = $"b_in_{phase}",
                ToNodeId = stationBus.Id, ToPortId = $"{phase}2"
            });
        }
        return sts;
    }

    private static TopologyNode AddTransformer(
        TopologyProject project, string id, string label, double primaryV, double secondaryV,
        double ratedKva = 1000, double noLoadW = 100, double loadLossW = 1000)
    {
        var xf = AddNode(project, id, "transformer", label, 900, 600);
        xf.Parameters["primaryVoltage"] = primaryV;
        xf.Parameters["secondaryVoltage"] = secondaryV;
        xf.Parameters["ratedPowerKva"] = ratedKva;
        xf.Parameters["noLoadLossW"] = noLoadW;
        xf.Parameters["loadLossW"] = loadLossW;
        xf.Parameters["impedancePercent"] = 5d;
        return xf;
    }

    private static TopologyNode AddPcs(
        TopologyProject project, string id, string label, double acVoltage, double ratedKw = 100)
    {
        var pcs = AddNode(project, id, "pcs", label, 920, 760);
        pcs.Parameters["acVoltage"] = acVoltage;
        pcs.Parameters["pcsRatedPowerKw"] = ratedKw;
        pcs.Parameters["pcsMaxPowerKw"] = ratedKw * 1.1;
        pcs.Parameters["pcsEfficiency"] = 0.98;
        pcs.Parameters["allowGridForming"] = true;
        return pcs;
    }

    private static void ConnectPhases(
        TopologyProject project, string edgePrefix,
        TopologyNode from, string[] fromPorts, TopologyNode to, string[] toPorts)
    {
        for (int i = 0; i < 3; i++)
        {
            project.Edges.Add(new TopologyEdge
            {
                Id = $"{edgePrefix}-{i}",
                FromNodeId = from.Id, FromPortId = fromPorts[i],
                ToNodeId = to.Id, ToPortId = toPorts[i]
            });
        }
    }

    [Fact]
    public void ProtectedBus_AllowsGenericTransformerDirectlyFeedingLowVoltagePcs()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (_, protectedBus) = AddProtectedOutputSts(project);
        var xf = AddTransformer(project, "stepdown-xf", "2级变压器", 35000, 380);
        var pcs = AddPcs(project, "low-voltage-pcs", "380V储能PCS", 380, 100);
        ConnectPhases(project, "bus-xf",
            protectedBus, new[] { "a2", "b2", "c2" },
            xf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "xf-pcs",
            xf, new[] { "sec_a", "sec_b", "sec_c" },
            pcs, new[] { "ac_a", "ac_b", "ac_c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(branch.OutputNetwork);
        var transformer = Assert.Single(output.Transformers);
        Assert.Equal(xf.Id, transformer.Id);
        Assert.Equal(35000, transformer.PrimaryVoltageV, 1);
        Assert.Equal(380, transformer.SecondaryVoltageV, 1);
        Assert.Equal(1000, transformer.RatedPowerKva, 1);
        Assert.Equal(0.1, transformer.NoLoadLossKw, 3);
        Assert.Equal(1.0, transformer.LoadLossKw, 3);
        var storage = Assert.Single(transformer.Storages);
        Assert.Equal(pcs.Id, storage.Id);
        Assert.Equal(100, storage.RatedPowerKw, 3);
        Assert.True(storage.GridFormingEnabled);
        Assert.Empty(output.Storages.Where(s => s.Id != pcs.Id));
    }

    [Fact]
    public void ProtectedBus_TransformerSecondaryBus_SupportsFeederLoadsAndNestedTransformer()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (_, protectedBus) = AddProtectedOutputSts(project);
        var mainXf = AddTransformer(project, "main-stepdown", "35/0.69kV变压器", 35000, 690, 1600);
        var bus690 = AddNode(project, "protected-bus-690", "ac_bus", "受保护690V母线", 900, 760);
        bus690.Parameters["nominalVoltage"] = 690d;

        var load = AddNode(project, "load690-direct", "load", "690V直挂负载", 980, 840);
        load.Parameters["ratedVoltage"] = 690d;
        load.Parameters["activePowerKw"] = -120d;
        load.Parameters["reactivePowerKvar"] = 20d;

        var feeder = AddNode(project, "load690-feeder", "ac_breaker", "690V馈线开关", 820, 840);
        feeder.Parameters["ratedVoltage"] = 690d;
        var fedLoad = AddNode(project, "load690-fed", "load", "馈线负载", 800, 920);
        fedLoad.Parameters["ratedVoltage"] = 690d;
        fedLoad.Parameters["activePowerKw"] = -80d;
        fedLoad.Parameters["reactivePowerKvar"] = 10d;

        var pcs = AddPcs(project, "pcs690", "690V储能PCS", 690, 300);
        var nestedXf = AddTransformer(project, "nested-380-xf", "690/380V变压器", 690, 380, 300);
        var bus380 = AddNode(project, "protected-bus-380", "ac_bus", "受保护380V母线", 1080, 930);
        bus380.Parameters["nominalVoltage"] = 380d;
        var load380 = AddNode(project, "load380", "load", "380V负载", 1080, 1010);
        load380.Parameters["ratedVoltage"] = 380d;
        load380.Parameters["activePowerKw"] = -50d;
        load380.Parameters["reactivePowerKvar"] = 5d;

        // 根保护母线也可经馈线断路器接通用变压器。
        var feederXf = AddNode(project, "xf-feeder", "ac_breaker", "变压器馈线开关", 760, 600);
        feederXf.Parameters["ratedVoltage"] = 35000d;

        ConnectPhases(project, "root-feeder",
            protectedBus, new[] { "a2", "b2", "c2" },
            feederXf, new[] { "a", "b", "c" });
        ConnectPhases(project, "feeder-xf",
            feederXf, new[] { "a2", "b2", "c2" },
            mainXf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "xf-bus690",
            mainXf, new[] { "sec_a", "sec_b", "sec_c" },
            bus690, new[] { "a", "b", "c" });
        ConnectPhases(project, "bus-load",
            bus690, new[] { "a2", "b2", "c2" }, load, new[] { "a", "b", "c" });
        ConnectPhases(project, "bus-feeder",
            bus690, new[] { "a2", "b2", "c2" }, feeder, new[] { "a", "b", "c" });
        ConnectPhases(project, "feeder-load",
            feeder, new[] { "a2", "b2", "c2" }, fedLoad, new[] { "a", "b", "c" });
        ConnectPhases(project, "bus-pcs",
            bus690, new[] { "a2", "b2", "c2" }, pcs, new[] { "ac_a", "ac_b", "ac_c" });
        ConnectPhases(project, "bus-nestedxf",
            bus690, new[] { "a2", "b2", "c2" }, nestedXf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "nested-bus380",
            nestedXf, new[] { "sec_a", "sec_b", "sec_c" }, bus380, new[] { "a", "b", "c" });
        ConnectPhases(project, "bus380-load",
            bus380, new[] { "a2", "b2", "c2" }, load380, new[] { "a", "b", "c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(
            Assert.Single(overlay!.StsBranches).OutputNetwork);
        var main = Assert.Single(output.Transformers);
        Assert.Equal("main-stepdown", main.Id);
        Assert.Equal("protected-bus-690", main.SecondaryBusId);
        Assert.Equal(2, main.Loads.Count);
        Assert.Equal(200, main.Loads.Sum(l => l.ActivePowerKw));
        Assert.Equal("pcs690", Assert.Single(main.Storages).Id);
        var nested = Assert.Single(main.Transformers);
        Assert.Equal("nested-380-xf", nested.Id);
        Assert.Equal("protected-bus-380", nested.SecondaryBusId);
        Assert.Equal("protected-bus-690", nested.PrimaryBusId);
        Assert.Equal(50, Assert.Single(nested.Loads).ActivePowerKw);
    }

    [Fact]
    public void ProtectedBus_RejectsTransformerSecondaryAssetVoltageMismatch()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (_, protectedBus) = AddProtectedOutputSts(project);
        var xf = AddTransformer(project, "mismatch-xf", "电压不匹配变压器", 35000, 690);
        var pcs = AddPcs(project, "mismatch-pcs", "380V储能PCS", 380, 100);
        ConnectPhases(project, "bus-xf",
            protectedBus, new[] { "a2", "b2", "c2" },
            xf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "xf-pcs",
            xf, new[] { "sec_a", "sec_b", "sec_c" },
            pcs, new[] { "ac_a", "ac_b", "ac_c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(save.Ok);
        Assert.Equal("STS_OUTPUT_ASSET_VOLTAGE_MISMATCH", save.Code);
        Assert.Contains("380", save.Message);
        Assert.Contains("690", save.Message);
    }

    [Fact]
    public void ProtectedBus_RejectsTransformerBoundToStationEmu()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (_, protectedBus) = AddProtectedOutputSts(project);
        var xf = AddTransformer(project, "bound-xf", "误绑定EMU的变压器", 35000, 690);
        xf.Parameters["emuId"] = "emu1";
        var load = AddNode(project, "bound-load", "load", "690V负载", 900, 760);
        load.Parameters["ratedVoltage"] = 690d;
        load.Parameters["activePowerKw"] = -100d;
        ConnectPhases(project, "bus-xf",
            protectedBus, new[] { "a2", "b2", "c2" },
            xf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "xf-load",
            xf, new[] { "sec_a", "sec_b", "sec_c" },
            load, new[] { "a", "b", "c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(save.Ok);
        Assert.Equal("STS_OUTPUT_ASSET_INVALID", save.Code);
        Assert.Contains("EMU", save.Message);
    }

    [Fact]
    public void StsOutput_DirectlyConnectsPvUnit_WithoutProtectedBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var sts = AddStsWithStationInputs(project);
        var pv = AddNode(project, "direct-pv", "pv_unit", "STS直连光伏", 1050, 760);
        pv.Parameters["acVoltage"] = 35000d;
        pv.Parameters["unitXfPrimaryV"] = 35000d;
        pv.Parameters["inverterRatedPowerKw"] = 100d;
        pv.Parameters["unitXfRatedKva"] = 100d;
        ConnectPhases(project, "sts-pv",
            sts, new[] { "out_a", "out_b", "out_c" },
            pv, new[] { "ac_a", "ac_b", "ac_c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(branch.OutputNetwork);
        Assert.Equal(pv.Id, output.BusId);
        var pvConfig = Assert.Single(output.PvUnits);
        Assert.Equal(pv.Id, pvConfig.Id);
        Assert.Empty(output.Loads);
        Assert.Equal(0, branch.ProtectedLoadActivePowerKw);
        Assert.DoesNotContain(overlay.PvUnits, unit => unit.Name == pv.Label);
    }

    [Fact]
    public void StsOutput_ThroughClosedOutputBreaker_ConnectsPvUnitAndRejectsOpenBreaker()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var sts = AddStsWithStationInputs(project);
        var breaker = AddNode(project, "pv-output-breaker", "ac_breaker", "光伏输出总开关", 850, 620);
        breaker.Parameters["ratedVoltage"] = 35000d;
        var pv = AddNode(project, "breaker-pv", "pv_unit", "经断路器接光伏", 1050, 760);
        pv.Parameters["acVoltage"] = 35000d;
        pv.Parameters["unitXfPrimaryV"] = 35000d;
        pv.Parameters["inverterRatedPowerKw"] = 100d;
        pv.Parameters["unitXfRatedKva"] = 100d;
        ConnectPhases(project, "sts-outbrk",
            sts, new[] { "out_a", "out_b", "out_c" },
            breaker, new[] { "a", "b", "c" });
        ConnectPhases(project, "outbrk-pv",
            breaker, new[] { "a2", "b2", "c2" },
            pv, new[] { "ac_a", "ac_b", "ac_c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(
            Assert.Single(overlay!.StsBranches).OutputNetwork);
        Assert.Equal(pv.Id, Assert.Single(output.PvUnits).Id);

        breaker.Parameters["closed"] = false;
        var open = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(open.Ok);
        Assert.Equal("STS_OUTPUT_BREAKER_OPEN", open.Code);
    }

    [Fact]
    public void StsOutput_DirectlyConnectsPvuBoxTransformer_WithoutProtectedBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var sts = AddStsWithStationInputs(project);
        var pvu = AddNode(project, "direct-pvu", "pvu", "直连光伏单元", 1100, 720);
        pvu.Parameters["name"] = "直连光伏单元";
        var xf = AddTransformer(project, "direct-pv-xf", "直连光伏箱变", 35000, 690, 1000);
        xf.Parameters["pvuId"] = pvu.Id;
        var pvBus = AddNode(project, "direct-pv-bus", "ac_bus", "直连光伏690母线", 1000, 820);
        pvBus.Parameters["nominalVoltage"] = 690d;
        var pvPcs = AddNode(project, "direct-pv-pcs", "pv_pcs", "直连光伏PCS", 1000, 900);
        pvPcs.Parameters["pvuId"] = pvu.Id;
        pvPcs.Parameters["acVoltage"] = 690d;
        var array = AddNode(project, "direct-pv-array", "pv_array", "直连光伏方阵", 1000, 1000);

        ConnectPhases(project, "sts-pvxf",
            sts, new[] { "out_a", "out_b", "out_c" },
            xf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "pvxf-bus",
            xf, new[] { "sec_a", "sec_b", "sec_c" },
            pvBus, new[] { "a", "b", "c" });
        ConnectPhases(project, "pvbus-pcs",
            pvBus, new[] { "a2", "b2", "c2" },
            pvPcs, new[] { "ac_a", "ac_b", "ac_c" });
        project.Edges.Add(new TopologyEdge
        {
            Id = "pv-pcs-dc-pos", FromNodeId = pvPcs.Id, FromPortId = "dc_pos",
            ToNodeId = array.Id, ToPortId = "dc_pos"
        });
        project.Edges.Add(new TopologyEdge
        {
            Id = "pv-pcs-dc-neg", FromNodeId = pvPcs.Id, FromPortId = "dc_neg",
            ToNodeId = array.Id, ToPortId = "dc_neg"
        });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(
            Assert.Single(overlay!.StsBranches).OutputNetwork);
        Assert.Equal(xf.Id, output.BusId);
        Assert.Equal(pvu.Id, Assert.Single(output.PvUnits).Id);
        Assert.DoesNotContain(overlay.PvUnits, unit => unit.Name == pvu.Label);
    }

    [Fact]
    public void StsOutput_DirectlyConnectsPcs_WithoutProtectedBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var sts = AddStsWithStationInputs(project);
        var pcs = AddPcs(project, "direct-pcs", "STS直连储能PCS", 35000, 100);
        ConnectPhases(project, "sts-pcs",
            sts, new[] { "out_a", "out_b", "out_c" },
            pcs, new[] { "ac_a", "ac_b", "ac_c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(
            Assert.Single(overlay!.StsBranches).OutputNetwork);
        Assert.Equal(pcs.Id, output.BusId);
        Assert.Equal(pcs.Id, Assert.Single(output.Storages).Id);
    }

    [Fact]
    public void StsOutput_DirectlyConnectsGenericTransformer_AndBuildsNestedBranch()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var sts = AddStsWithStationInputs(project);
        var xf = AddTransformer(project, "direct-xf", "STS直连变压器", 35000, 400, 500);
        var load = AddNode(project, "direct-xf-load", "load", "直连低压负载", 1050, 900);
        load.Parameters["ratedVoltage"] = 400d;
        load.Parameters["activePowerKw"] = -120d;
        ConnectPhases(project, "sts-xf",
            sts, new[] { "out_a", "out_b", "out_c" },
            xf, new[] { "pri_a", "pri_b", "pri_c" });
        ConnectPhases(project, "xf-load",
            xf, new[] { "sec_a", "sec_b", "sec_c" },
            load, new[] { "a", "b", "c" });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(branch.OutputNetwork);
        Assert.Equal(xf.Id, output.BusId);
        var transformer = Assert.Single(output.Transformers);
        Assert.Equal(xf.Id, transformer.Id);
        Assert.Equal(400, transformer.SecondaryVoltageV, 1);
        Assert.Equal(120, Assert.Single(output.AllLoads()).ActivePowerKw, 1);
        Assert.Equal(120, branch.ProtectedLoadActivePowerKw, 1);
    }

    [Fact]
    public void ProtectedBus_AllowsDirectPvPcsBranch_WithoutDedicatedPvTransformer()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (_, protectedBus) = AddProtectedOutputSts(project);
        var pvPcs = AddNode(project, "protected-pv-pcs", "pv_pcs", "光伏 PCS 支路", 960, 740);
        pvPcs.Parameters["acVoltage"] = 35000d;
        pvPcs.Parameters["pcsRatedPowerKw"] = 320d;
        pvPcs.Parameters["pcsMaxPowerKw"] = 352d;
        pvPcs.Parameters["pcsEfficiency"] = 0.99d;
        var pvArray = AddNode(project, "protected-pv-array", "pv_array", "光伏方阵", 960, 880);
        pvArray.Parameters["moduleModel"] = "TSM-NEG21C.20Q";
        pvArray.Parameters["stringCount"] = 16d;
        pvArray.Parameters["modulesPerString"] = 30d;

        ConnectPhases(project, "bus-pvpcs",
            protectedBus, new[] { "a2", "b2", "c2" },
            pvPcs, new[] { "ac_a", "ac_b", "ac_c" });
        project.Edges.Add(new TopologyEdge
        {
            Id = "pvpcs-arr-pos",
            FromNodeId = pvPcs.Id,
            FromPortId = "dc_pos",
            ToNodeId = pvArray.Id,
            ToPortId = "dc_pos"
        });
        project.Edges.Add(new TopologyEdge
        {
            Id = "pvpcs-arr-neg",
            FromNodeId = pvPcs.Id,
            FromPortId = "dc_neg",
            ToNodeId = pvArray.Id,
            ToPortId = "dc_neg"
        });

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        Assert.Empty(overlay!.PvUnits);
        var output = Assert.IsType<EssSimulator.Configuration.StsProtectedOutputNetworkConfig>(
            Assert.Single(overlay.StsBranches).OutputNetwork);
        var pv = Assert.Single(output.PvUnits);
        Assert.Equal(pvPcs.Id, pv.Id);
        Assert.Equal(1, pv.Unit.InverterCount);
        Assert.Equal(320d, pv.Unit.InverterRatedPowerKw, 1);
        Assert.Equal(35000d, pv.Unit.InverterAcVoltageV, 1);
    }
}
