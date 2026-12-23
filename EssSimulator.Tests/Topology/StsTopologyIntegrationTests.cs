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
    public void Template_IsSwitchBlockWithBusSelectorsAndNoElectricalPorts()
    {
        var tpl = TopologyTemplates.Get("sts");
        Assert.NotNull(tpl);
        Assert.Equal("静态转换开关（STS）", tpl!.Name);
        Assert.Equal("开关", tpl.Category);
        Assert.False(tpl.IsVoltageSource);
        Assert.False(tpl.IsVirtual);
        Assert.Empty(tpl.Ports);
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
}
