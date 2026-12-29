using EssSimulator.Web.Topology;

namespace EssSimulator.Tests.Topology;

public class TopologyStatePropagationTests
{
    private static TopologyNode AddNode(
        TopologyProject project, string id, string templateId, string label, double y,
        Dictionary<string, object?>? overrides = null)
    {
        var node = new TopologyNode { Id = id, TemplateId = templateId, Label = label, X = 300, Y = y };
        foreach (var kv in TopologyTemplates.Get(templateId)!.DefaultParameters)
            node.Parameters[kv.Key] = kv.Value;
        if (overrides != null)
            foreach (var kv in overrides) node.Parameters[kv.Key] = kv.Value;
        project.Nodes.Add(node);
        return node;
    }

    private static TopologyProject BuildGridTransformerPlant()
    {
        var project = new TopologyProject();
        AddNode(project, "grid1", "grid", "电网", 0);
        AddNode(project, "bus220", "ac_bus", "220kV母线", 100,
            new() { ["nominalVoltage"] = 220000d });
        AddNode(project, "incoming-breaker", "ac_breaker", "主变进线开关", 180,
            new() { ["ratedVoltage"] = 220000d, ["closed"] = true });
        AddNode(project, "xf1", "transformer", "主变", 260,
            new() { ["primaryVoltage"] = 220000d, ["secondaryVoltage"] = 35000d });
        AddNode(project, "bus35", "ac_bus", "35kV母线", 360,
            new() { ["nominalVoltage"] = 35000d });

        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(new TopologyEdge { Id = $"grid-bus-{phase}", FromNodeId = "grid1", FromPortId = phase, ToNodeId = "bus220", ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"bus-brk-{phase}", FromNodeId = "bus220", FromPortId = $"{phase}2", ToNodeId = "incoming-breaker", ToPortId = phase });
            project.Edges.Add(new TopologyEdge { Id = $"brk-xf-{phase}", FromNodeId = "incoming-breaker", FromPortId = $"{phase}2", ToNodeId = "xf1", ToPortId = $"pri_{phase}" });
            project.Edges.Add(new TopologyEdge { Id = $"xf-bus35-{phase}", FromNodeId = "xf1", FromPortId = $"sec_{phase}", ToNodeId = "bus35", ToPortId = phase });
        }
        return project;
    }

    [Fact]
    public void Secondary_bus_inherits_voltage_through_closed_path_and_loses_it_when_breaker_opens()
    {
        var project = BuildGridTransformerPlant();
        TopologyValidator.RefreshAcBusEnergization(project);
        var bus220 = project.Nodes.Single(n => n.Id == "bus220");
        var bus35 = project.Nodes.Single(n => n.Id == "bus35");
        Assert.True(bus220.Parameters["energized"] is true);
        Assert.True(bus35.Parameters["energized"] is true);
        Assert.Equal(35000d, TopologyParamHelper.GetDouble(bus35.Parameters, "nominalVoltage", 0), 1);
        Assert.Equal("xf1", bus35.Parameters["sourceNodeId"]?.ToString());

        project.Nodes.Single(n => n.Id == "incoming-breaker").Parameters["closed"] = false;
        TopologyValidator.RefreshAcBusEnergization(project);
        Assert.True(bus220.Parameters["energized"] is true);
        Assert.False(bus35.Parameters["energized"] is true);
        Assert.Null(bus35.Parameters["sourceNodeId"]);
    }

    [Fact]
    public void Transformer_secondary_terminal_has_no_voltage_without_primary_supply()
    {
        var project = BuildGridTransformerPlant();
        var liveSec = TopologyStatePropagation.EvaluateTerminal(project, "xf1", "sec_a");
        Assert.True(liveSec.Energized);
        Assert.Equal(35000d, liveSec.VoltageV, 1);
        Assert.Equal("xf1", liveSec.SourceNodeId);

        // 断开一次侧主变进线开关后，二次侧端子不能凭空带电。
        project.Nodes.Single(n => n.Id == "incoming-breaker").Parameters["closed"] = false;
        var deEnergizedSec = TopologyStatePropagation.EvaluateTerminal(project, "xf1", "sec_a");
        Assert.False(deEnergizedSec.Energized);
        Assert.Equal(0, deEnergizedSec.VoltageV);
        Assert.Null(deEnergizedSec.SourceNodeId);
    }
}
