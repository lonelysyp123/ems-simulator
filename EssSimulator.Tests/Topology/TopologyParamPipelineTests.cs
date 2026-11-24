using EssSimulator.Web.Topology;
using Xunit;

namespace EssSimulator.Tests.Topology;

/// <summary>
/// 组态 PCS/BMS 参数到运行时配置的传递：PCS 交流最大电流、BMS Pack/簇内阻、
/// 以及单元变容量/变比以组态变压器节点为准。
/// </summary>
public class TopologyParamPipelineTests
{
    private static TopologyNode Node(string id, string templateId, string label,
        Dictionary<string, object?>? overrides = null, double x = 0, double y = 0)
    {
        var tpl = TopologyTemplates.Get(templateId)!;
        var p = new Dictionary<string, object?>(tpl.DefaultParameters);
        if (overrides != null)
        {
            foreach (var kv in overrides)
                p[kv.Key] = kv.Value;
        }
        return new TopologyNode { Id = id, TemplateId = templateId, Label = label, Parameters = p, X = x, Y = y };
    }

    private static TopologyEdge Edge(string id, string from, string fromPort, string to, string toPort) => new()
    {
        Id = id,
        FromNodeId = from,
        FromPortId = fromPort,
        ToNodeId = to,
        ToPortId = toPort
    };

    private static TopologyProject CabinetProject(double maxCurrent = 200)
    {
        var pcsParams = new Dictionary<string, object?>
        {
            ["emuId"] = "e1",
            ["pcsRatedPowerKw"] = 125d,
            ["pcsMaxPowerKw"] = 130.5d,
            ["maxCurrent"] = maxCurrent,
            ["pcsEfficiency"] = 0.98d,
            ["dcVoltageMin"] = 728d,
            ["dcVoltageMax"] = 936d,
            ["acVoltageMin"] = 323d,
            ["acVoltageMax"] = 437d
        };
        var bmsParams = new Dictionary<string, object?>
        {
            ["name"] = "BMS-01",
            ["clusterCount"] = 1d,
            ["packCount"] = 5d,
            ["cellSeriesCount"] = 52d,
            ["cellParallelCount"] = 1d,
            ["cellNominalVoltage"] = 3.2d,
            ["cellNominalCapacity"] = 314d,
            ["cellInitialSoc"] = 0.5d,
            ["rackInternalResistance"] = 0.005d,
            ["packInternalResistance"] = 0.005d,
            ["clusterInternalResistance"] = 0.05d
        };
        var xfParams = new Dictionary<string, object?>
        {
            ["emuId"] = "e1",
            ["primaryVoltage"] = 35000d,
            ["secondaryVoltage"] = 380d,
            ["ratedPowerKva"] = 5000d,
            ["impedancePercent"] = 4d,
            ["noLoadLossW"] = 100d,
            ["loadLossW"] = 200d
        };

        return new TopologyProject
        {
            Id = "cabinet-261",
            Name = "单柜体测试",
            Nodes =
            {
                Node("e1", "emu", "EMU-1", y: 600),
                Node("p1", "pcs", "PCS-01", pcsParams, x: 100, y: 720),
                Node("b1", "bms", "BMS-01", bmsParams, x: 100, y: 900),
                Node("xf1", "transformer", "2级变压器", xfParams, x: 100, y: 500)
            },
            Edges =
            {
                Edge("d1", "p1", "dc_pos", "b1", "dc_pos"),
                Edge("d2", "p1", "dc_neg", "b1", "dc_neg")
            }
        };
    }

    [Fact]
    public void Convert_applies_pcs_max_current_and_bms_resistances()
    {
        var (overlay, validation) = TopologyRuntimeConverter.Convert(CabinetProject());

        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Equal(200, overlay!.Pcs!.MaxCurrent, 3);
        Assert.Equal(323, overlay.Pcs.AcVoltageRangeMin, 3);
        Assert.Equal(437, overlay.Pcs.AcVoltageRangeMax, 3);

        var bms = Assert.Single(overlay.EssUnits).Bms[0];
        Assert.Equal(0.005, bms.PackInternalResistance, 6);
        Assert.Equal(0.05, bms.ClusterInternalResistance, 6);
        Assert.Equal(0.005, bms.RackInternalResistance, 6);
    }

    [Fact]
    public void Convert_auto_estimates_pcs_max_current_when_zero()
    {
        var (overlay, validation) = TopologyRuntimeConverter.Convert(CabinetProject(maxCurrent: 0));

        Assert.True(validation.Ok, validation.Message);
        // 130.5kW / (√3 × 380V) × 1.1 ≈ 218A
        Assert.InRange(overlay!.Pcs!.MaxCurrent, 215, 222);
    }

    [Fact]
    public void Convert_uses_bound_unit_transformer_node_for_rating_and_ratio()
    {
        var (overlay, validation) = TopologyRuntimeConverter.Convert(CabinetProject());

        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(5000, overlay!.UnitTransformer!.RatedPower, 3);
        Assert.Equal(35000, overlay.UnitTransformer.PrimaryVoltage, 3);
        Assert.Equal(380, overlay.UnitTransformer.SecondaryVoltage, 3);
        Assert.Equal(380, overlay.Pcs!.AcVoltageNominal, 3);
    }

    [Fact]
    public void Templates_expose_the_new_parameters()
    {
        Assert.Contains(TopologyTemplates.Get("pcs")!.Parameters, p => p.Key == "maxCurrent");
        var bms = TopologyTemplates.Get("bms")!;
        Assert.Contains(bms.Parameters, p => p.Key == "packInternalResistance");
        Assert.Contains(bms.Parameters, p => p.Key == "clusterInternalResistance");
    }
}
