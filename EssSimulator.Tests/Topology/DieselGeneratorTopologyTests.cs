using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.Web.Topology;

namespace EssSimulator.Tests.Topology;

public class DieselGeneratorTopologyTests
{
    private static Dictionary<string, object?> DieselParams(double ratedKw = 1000, double voltage = 35000)
    {
        var p = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in TopologyTemplates.Get("diesel_generator")!.DefaultParameters)
            p[kv.Key] = kv.Value;
        p["name"] = "柴发1";
        p["ratedPowerKw"] = ratedKw;
        p["acNominalLineVoltageV"] = voltage;
        return p;
    }

    private static TopologyNode AddDiesel(
        TopologyProject project,
        TopologyNode bus,
        string? id = null,
        double ratedKw = 1000,
        double voltage = 35000,
        bool connect = true)
    {
        string nodeId = id ?? "dg-" + Guid.NewGuid().ToString("N")[..6];
        var node = new TopologyNode
        {
            Id = nodeId,
            TemplateId = "diesel_generator",
            Label = "柴发1",
            X = bus.X + 420,
            Y = bus.Y + 180,
            Parameters = DieselParams(ratedKw, voltage)
        };
        project.Nodes.Add(node);
        if (connect)
        {
            project.Edges.Add(new TopologyEdge { Id = nodeId + "-ea", FromNodeId = nodeId, FromPortId = "ac_a", ToNodeId = bus.Id, ToPortId = "a2" });
            project.Edges.Add(new TopologyEdge { Id = nodeId + "-eb", FromNodeId = nodeId, FromPortId = "ac_b", ToNodeId = bus.Id, ToPortId = "b2" });
            project.Edges.Add(new TopologyEdge { Id = nodeId + "-ec", FromNodeId = nodeId, FromPortId = "ac_c", ToNodeId = bus.Id, ToPortId = "c2" });
        }
        return node;
    }

    [Fact]
    public void Template_IsInjectionLike_WithThreeAcPorts()
    {
        var tpl = TopologyTemplates.Get("diesel_generator");

        Assert.NotNull(tpl);
        Assert.False(tpl!.IsVoltageSource);
        Assert.Equal(3, tpl.Ports.Count);
        Assert.All(tpl.Ports, p => Assert.False(p.IsVoltageSourcePort));
        Assert.All(tpl.Ports, p => Assert.Equal("ac_phase", p.Kind));
        Assert.All(tpl.Ports, p => Assert.Equal("bottom", p.Side));
    }

    [Fact]
    public void Valid35kBusDiesel_PassesSaveAndConvertsToOverlay()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var node = AddDiesel(project, bus35, ratedKw: 800);
        node.Parameters["startDelaySec"] = 4d;
        node.Parameters["warmupSec"] = 6d;
        node.Parameters["rampKwPerSec"] = 150d;
        node.Parameters["enableIslandMode"] = true;
        node.Parameters["islandLossConfirmSec"] = 0.3d;
        node.Parameters["islandVoltageRampSec"] = 0.7d;
        node.Parameters["gridRestoreConfirmSec"] = 8d;
        node.Parameters["autoReconnectOnGridRestore"] = true;

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);

        var (overlay, convert) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(convert.Ok, convert.Code + ": " + convert.Message);
        Assert.NotNull(overlay);
        var cfg = Assert.IsType<EssSimulator.Configuration.DieselGeneratorConfig>(overlay!.DieselGenerator);
        Assert.Equal("柴发1", cfg.Name);
        Assert.Equal(800, cfg.RatedPowerKw);
        Assert.Equal(35000, cfg.AcNominalLineVoltageV);
        Assert.Equal(4, cfg.StartDelaySec);
        Assert.Equal(6, cfg.WarmupSec);
        Assert.Equal(150, cfg.RampKwPerSec);
        Assert.True(cfg.EnableIslandMode);
        Assert.Equal(0.3, cfg.IslandLossConfirmSec);
        Assert.Equal(0.7, cfg.IslandVoltageRampSec);
        Assert.Equal(8, cfg.GridRestoreConfirmSec);
        Assert.True(cfg.AutoReconnectOnGridRestore);
        Assert.Contains(overlay.Notes, n => n.Contains("柴发1") && n.Contains("35 kV"));
    }

    [Fact]
    public void DuplicateDiesel_IsRejected()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        AddDiesel(project, bus35, "dg-a");
        AddDiesel(project, bus35, "dg-b");

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_DUPLICATE", validation.Code);

        var (overlay, convert) = TopologyRuntimeConverter.Convert(project);
        Assert.Null(overlay);
        Assert.Equal("DIESEL_DUPLICATE", convert.Code);
    }

    [Fact]
    public void DieselOn220kBus_IsRejectedAsNotStation35()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var busHv = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 220000);
        AddDiesel(project, busHv, voltage: 220000);

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_BUS35_ONLY", validation.Code);
    }

    [Fact]
    public void DieselRatedVoltageMismatch_IsRejectedOnConnectRule()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        AddDiesel(project, bus35, voltage: 10000);

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_BUS_MISMATCH", validation.Code);
    }

    [Fact]
    public void UnconnectedDiesel_IsRejectedForApply()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        AddDiesel(project, bus35, connect: false);

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_BUS35_ONLY", validation.Code);
    }

    [Fact]
    public void InvalidDieselParameters_AreRejected()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var node = AddDiesel(project, bus35);
        node.Parameters["ratedPowerFactor"] = 0d;

        var validation = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_CONFIG_INVALID", validation.Code);
    }

    [Fact]
    public void DieselRatedVoltageMismatch_IsRejectedEvenWhenBusNominalIsMissing()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var bus35 = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        // 新拖入的母线可能尚未推导 nominalVoltage；不能因此放过 690 V 柴发接到 35 kV 网络。
        bus35.Parameters["nominalVoltage"] = 0d;
        AddDiesel(project, bus35, voltage: 690);

        var validation = TopologyValidator.ValidateProjectForSave(project);

        Assert.False(validation.Ok);
        Assert.Equal("DIESEL_BUS_MISMATCH", validation.Code);
        Assert.Contains(bus35.Id, validation.ProblemNodeIds);
    }

    [Fact]
    public void DieselFrequencyMismatch_IsRejectedAndWithinSyncTolerancePasses()
    {
        var mismatch = TopologyScaffold.BuildRadial(1);
        var busMismatch = mismatch.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var mismatchDiesel = AddDiesel(mismatch, busMismatch);
        mismatchDiesel.Parameters["frequencyNominalHz"] = 60d;

        var rejected = TopologyValidator.ValidateProjectForSave(mismatch);

        Assert.False(rejected.Ok);
        Assert.Equal("DIESEL_FREQUENCY_MISMATCH", rejected.Code);
        Assert.Contains(mismatchDiesel.Id, rejected.ProblemNodeIds);

        var matching = TopologyScaffold.BuildRadial(1);
        var busMatching = matching.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var matchingDiesel = AddDiesel(matching, busMatching);
        // 默认同期频率容差 0.2 Hz；49.9 Hz 的机组可以同期并网。
        matchingDiesel.Parameters["frequencyNominalHz"] = 49.9d;

        var accepted = TopologyValidator.ValidateProjectForSave(matching);

        Assert.True(accepted.Ok, accepted.Code + ": " + accepted.Message);
    }

    [Fact]
    public void DieselOnSecondStationSection_ReportsUnsupportedSectionInsteadOfGenericWiringError()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var busHv = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 220000);
        var secondTransformer = new TopologyNode
        {
            Id = "second-station-transformer",
            TemplateId = "transformer",
            Label = "第二台站用主变",
            X = 700,
            Y = 420
        };
        foreach (var kv in TopologyTemplates.Get("transformer")!.DefaultParameters)
            secondTransformer.Parameters[kv.Key] = kv.Value;
        secondTransformer.Parameters["primaryVoltage"] = 220000d;
        secondTransformer.Parameters["secondaryVoltage"] = 35000d;
        project.Nodes.Add(secondTransformer);
        var secondBus = new TopologyNode
        {
            Id = "second-35k-section",
            TemplateId = "ac_bus",
            Label = "35kV 第二分段",
            X = 650,
            Y = 580
        };
        foreach (var kv in TopologyTemplates.Get("ac_bus")!.DefaultParameters)
            secondBus.Parameters[kv.Key] = kv.Value;
        secondBus.Parameters["nominalVoltage"] = 35000d;
        project.Nodes.Add(secondBus);
        project.Edges.Add(new TopologyEdge
        {
            Id = "second-xfmr-primary", FromNodeId = busHv.Id, FromPortId = "a2",
            ToNodeId = secondTransformer.Id, ToPortId = "pri_a"
        });
        project.Edges.Add(new TopologyEdge
        {
            Id = "second-xfmr-secondary", FromNodeId = secondTransformer.Id, FromPortId = "sec_a",
            ToNodeId = secondBus.Id, ToPortId = "a"
        });
        var diesel = AddDiesel(project, secondBus);

        var mapping = TopologyElectricalMapper.Map(project);
        Assert.Equal(RuntimeBusIds.StationSection(1), mapping.BusRuntimeIds[secondBus.Id]);
        var validation = TopologyValidator.ValidateDieselGeneratorNodes(project);

        Assert.NotNull(validation);
        Assert.False(validation!.Ok);
        Assert.Equal("DIESEL_SECTION_UNSUPPORTED", validation.Code);
        Assert.Contains(diesel.Id, validation.ProblemNodeIds);
    }
}
