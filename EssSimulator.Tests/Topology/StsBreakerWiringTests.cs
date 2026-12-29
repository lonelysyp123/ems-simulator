using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Web.Topology;

namespace EssSimulator.Tests.Topology;

public class StsBreakerWiringTests
{
    private static TopologyNode AddNode(TopologyProject project, string id, string templateId, string label, double x, double y)
    {
        var node = new TopologyNode { Id = id, TemplateId = templateId, Label = label, X = x, Y = y };
        foreach (var kv in TopologyTemplates.Get(templateId)!.DefaultParameters)
            node.Parameters[kv.Key] = kv.Value;
        project.Nodes.Add(node);
        return node;
    }

    private static (TopologyNode Sts, TopologyNode Load, TopologyNode StationBus) AddPortWiredSts(TopologyProject project)
    {
        var bus = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 35000);
        var sts = AddNode(project, "sts1", "sts", "35kV STS", 760, 380);
        sts.Parameters["voltageProfileId"] = StsVoltageProfileCatalog.Mv35kId;
        var load = AddNode(project, "direct-load", "load", "受保护负载", 1080, 560);
        load.Parameters["ratedVoltage"] = 35000d;
        load.Parameters["activePowerKw"] = -600d;
        load.Parameters["reactivePowerKvar"] = 100d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"a-{phase}", FromNodeId = sts.Id, FromPortId = $"a_in_{phase}", ToNodeId = bus.Id, ToPortId = $"{phase}2" });
            project.Edges.Add(new TopologyEdge { Id = $"b-{phase}", FromNodeId = sts.Id, FromPortId = $"b_in_{phase}", ToNodeId = bus.Id, ToPortId = $"{phase}2" });
            project.Edges.Add(new TopologyEdge { Id = $"out-{phase}", FromNodeId = sts.Id, FromPortId = $"out_{phase}", ToNodeId = load.Id, ToPortId = phase });
        }
        return (sts, load, bus);
    }

    [Fact]
    public void StsInputThroughClosedSeriesBreaker_MapsUpstreamBus_AndOpenBreakerIsRejected()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, stationBus) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("b_in_", StringComparison.Ordinal));
        var breaker = AddNode(project, "sts-input-breaker", "ac_breaker", "STS B路上游断路器", 760, 300);
        breaker.Parameters["ratedVoltage"] = 35000d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"in-brk-{phase}", FromNodeId = stationBus.Id, FromPortId = $"{phase}2", ToNodeId = breaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"brk-sts-{phase}", FromNodeId = breaker.Id, FromPortId = $"{phase}2", ToNodeId = sts.Id, ToPortId = $"b_in_{phase}" });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(RuntimeBusIds.Station35, branch.SourceBBusId);
        Assert.Contains(overlay.MvBreakers, b => b.NodeId == breaker.Id);

        breaker.Parameters["closed"] = false;
        var open = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(open.Ok);
        Assert.Equal("STS_INPUT_BREAKER_OPEN", open.Code);
    }

    [Fact]
    public void ProtectedOutputAndFeederBreakers_AreAllowed_AndOpenFeederDeEnergizesItsBranch()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, directLoad, _) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == directLoad.Id || e.ToNodeId == directLoad.Id);
        project.Nodes.Remove(directLoad);
        var bus = AddNode(project, "protected-bus", "ac_bus", "关键负荷保护母线", 960, 560);
        bus.Parameters["nominalVoltage"] = 35000d;
        var load1 = AddNode(project, "protected-load-1", "load", "照明负载", 920, 720);
        var load2 = AddNode(project, "protected-load-2", "load", "控制负载", 1040, 720);
        foreach (var (load, active) in new[] { (load1, -320d), (load2, -280d) })
        {
            load.Parameters["ratedVoltage"] = 35000d;
            load.Parameters["activePowerKw"] = active;
            load.Parameters["reactivePowerKvar"] = 30d;
        }
        var mainBreaker = AddNode(project, "protected-main-breaker", "ac_breaker", "受保护母线总开关", 930, 500);
        var feederBreaker = AddNode(project, "protected-load-breaker", "ac_breaker", "关键照明馈线开关", 900, 640);
        mainBreaker.Parameters["ratedVoltage"] = 35000d;
        feederBreaker.Parameters["ratedVoltage"] = 35000d;
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("out_", StringComparison.Ordinal));
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"out-brk-{phase}", FromNodeId = sts.Id, FromPortId = $"out_{phase}", ToNodeId = mainBreaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"brk-bus-{phase}", FromNodeId = mainBreaker.Id, FromPortId = $"{phase}2", ToNodeId = bus.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"bus-feeder-{phase}", FromNodeId = bus.Id, FromPortId = $"{phase}2", ToNodeId = feederBreaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"feeder-load1-{phase}", FromNodeId = feederBreaker.Id, FromPortId = $"{phase}2", ToNodeId = load1.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"bus-load2-{phase}", FromNodeId = bus.Id, FromPortId = $"{phase}2", ToNodeId = load2.Id, ToPortId = phase });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var network = Assert.Single(overlay!.StsBranches).OutputNetwork!;
        Assert.Equal(2, network.Loads.Count);
        Assert.Equal(600, network.Loads.Sum(l => l.ActivePowerKw));

        // 馈线断路器分闸：工程仍合法，该负载退出运行时受保护网络，但不得回落为站级负载。
        feederBreaker.Parameters["closed"] = false;
        var openSave = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(openSave.Ok, openSave.Code + ": " + openSave.Message);
        var (openOverlay, openValidation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(openValidation.Ok, openValidation.Code + ": " + openValidation.Message);
        var openNetwork = Assert.Single(openOverlay!.StsBranches).OutputNetwork!;
        Assert.Equal("protected-load-2", Assert.Single(openNetwork.Loads).Id);
        Assert.Equal(280, openNetwork.Loads.Sum(l => l.ActivePowerKw));
        Assert.Equal(0, openOverlay.Load!.ActivePowerPlan);
    }

    [Fact]
    public void DieselThroughClosedInputBreakerToStsA_StillMapsToDedicatedMainsZone()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("a_in_", StringComparison.Ordinal));
        var diesel = AddNode(project, "dg-via-breaker", "diesel_generator", "经断路器直连A柴发", 500, 300);
        diesel.Parameters["ratedPowerKw"] = 800d;
        diesel.Parameters["enableIslandMode"] = true;
        var breaker = AddNode(project, "dg-output-breaker", "ac_breaker", "柴发出线断路器", 640, 340);
        breaker.Parameters["ratedVoltage"] = 35000d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"dg-brk-{phase}", FromNodeId = diesel.Id, FromPortId = $"ac_{phase}", ToNodeId = breaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"brk-stsA-{phase}", FromNodeId = breaker.Id, FromPortId = $"{phase}2", ToNodeId = sts.Id, ToPortId = $"a_in_{phase}" });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        Assert.Equal(RuntimeBusIds.Station35Mains, overlay!.DieselGenerator!.HostBusId);
        Assert.Equal(RuntimeBusIds.Station35Mains, Assert.Single(overlay.StsBranches).SourceABusId);
    }

    [Fact]
    public void TransformerSecondaryThroughClosedBreakerToStsB_UsesPortContractAndMapsRuntimeBus()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("b_in_", StringComparison.Ordinal));
        var busHv = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 220000);
        var xf = AddNode(project, "sts-feed-transformer", "transformer", "35kV供电主变", 900, 420);
        xf.Parameters["primaryVoltage"] = 220000d;
        xf.Parameters["secondaryVoltage"] = 35000d;
        xf.Parameters["ratedPowerKva"] = 31500d;
        var breaker = AddNode(project, "sts-feed-breaker", "ac_breaker", "35kV输入断路器", 900, 380);
        breaker.Parameters["ratedVoltage"] = 35000d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"feed-xf-pri-{phase}", FromNodeId = busHv.Id, FromPortId = $"{phase}2", ToNodeId = xf.Id, ToPortId = $"pri_{phase}" });
            project.Edges.Add(new TopologyEdge { Id = $"feed-xf-brk-{phase}", FromNodeId = xf.Id, FromPortId = $"sec_{phase}", ToNodeId = breaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"feed-brk-sts-{phase}", FromNodeId = breaker.Id, FromPortId = $"{phase}2", ToNodeId = sts.Id, ToPortId = $"b_in_{phase}" });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(RuntimeBusIds.Station35Mains, branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.StationSection(1), branch.SourceBBusId);
        Assert.Contains(overlay.StationSections, s => s.BusId == branch.SourceBBusId);

        // 输入开关分闸时明确提示，不把已连好的变压器路径误报成“另一端类型不允许”。
        breaker.Parameters["closed"] = false;
        var open = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(open.Ok);
        Assert.Equal("STS_INPUT_BREAKER_OPEN", open.Code);
    }

    [Fact]
    public void TransformerSecondaryDirectlyWiredToStsB_IsAcceptedAndUsesSameRuntimeBinding()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("b_in_", StringComparison.Ordinal));
        var busHv = project.Nodes.Single(n => n.TemplateId == "ac_bus"
            && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage", 0) == 220000);
        var xf = AddNode(project, "sts-direct-transformer", "transformer", "直接供电主变", 900, 420);
        xf.Parameters["primaryVoltage"] = 220000d;
        xf.Parameters["secondaryVoltage"] = 35000d;
        xf.Parameters["ratedPowerKva"] = 31500d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"direct-xf-pri-{phase}", FromNodeId = busHv.Id, FromPortId = $"{phase}2", ToNodeId = xf.Id, ToPortId = $"pri_{phase}" });
            project.Edges.Add(new TopologyEdge { Id = $"direct-xf-sts-{phase}", FromNodeId = xf.Id, FromPortId = $"sec_{phase}", ToNodeId = sts.Id, ToPortId = $"b_in_{phase}" });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.True(save.Ok, save.Code + ": " + save.Message);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Code + ": " + validation.Message);
        var branch = Assert.Single(overlay!.StsBranches);
        Assert.Equal(RuntimeBusIds.StationSection(1), branch.SourceBBusId);
        Assert.Contains(overlay.StationSections, s => s.BusId == branch.SourceBBusId);
    }

    [Fact]
    public void TransformerPrimaryThroughBreakerToStsInput_IsRejectedBySupplyDirectionContract()
    {
        var project = TopologyScaffold.BuildRadial(1);
        var (sts, _, _) = AddPortWiredSts(project);
        project.Edges.RemoveAll(e => e.FromNodeId == sts.Id && e.FromPortId.StartsWith("b_in_", StringComparison.Ordinal));
        var xf = AddNode(project, "wrong-side-transformer", "transformer", "反向接入变压器", 900, 420);
        xf.Parameters["primaryVoltage"] = 220000d;
        xf.Parameters["secondaryVoltage"] = 35000d;
        xf.Parameters["ratedPowerKva"] = 31500d;
        var breaker = AddNode(project, "wrong-side-breaker", "ac_breaker", "反向输入断路器", 900, 380);
        breaker.Parameters["ratedVoltage"] = 35000d;
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"wrong-xf-pri-{phase}", FromNodeId = xf.Id, FromPortId = $"pri_{phase}", ToNodeId = breaker.Id, ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"wrong-brk-sts-{phase}", FromNodeId = breaker.Id, FromPortId = $"{phase}2", ToNodeId = sts.Id, ToPortId = $"b_in_{phase}" });
        }

        var save = TopologyValidator.ValidateProjectForSave(project);
        Assert.False(save.Ok);
        Assert.Equal("STS_PORT_BUS", save.Code);
        Assert.Contains("一次侧", save.Message);
        Assert.Contains("二次侧", save.Message);
    }
}
