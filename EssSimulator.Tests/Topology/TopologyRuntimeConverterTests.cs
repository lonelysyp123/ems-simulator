using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.Web.Topology;
using Xunit;

namespace EssSimulator.Tests.Topology;

public class TopologyRuntimeConverterTests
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

    /// <summary>两台 EMU×3 台 PCS：按 emuId 分组生成单元，BMS 与 PCS 按位对齐，无 PCS 的 EMU 跳过。</summary>
    [Fact]
    public void Convert_builds_ess_units_grouped_by_emu_id()
    {
        var project = new TopologyProject
        {
            Id = "p1",
            Name = "测试工程",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("e2", "emu", "EMU-2", y: 700),
                Node("e3", "emu", "EMU-空闲", y: 800),
                // 单元 1：3 台 PCS + DC 母线 + 3 台 BMS
                Node("p1a", "pcs", "PCS-1A", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 100, y: 720),
                Node("p1b", "pcs", "PCS-1B", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 200, y: 720),
                Node("p1c", "pcs", "PCS-1C", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 300, y: 720),
                Node("dc1", "dc_bus", "DC-1"),
                Node("b1a", "bms", "BMS-1A", new Dictionary<string, object?> { ["clusterCount"] = 8d, ["name"] = "BMS-1A" }, x: 100, y: 900),
                Node("b1b", "bms", "BMS-1B", new Dictionary<string, object?> { ["clusterCount"] = 10d, ["name"] = "BMS-1B" }, x: 200, y: 900),
                Node("b1c", "bms", "BMS-1C", new Dictionary<string, object?> { ["clusterCount"] = 12d, ["name"] = "BMS-1C" }, x: 300, y: 900),
                // 单元 2：3 台 PCS，无任何 BMS 连线（缺位用默认配置补齐）
                Node("p2a", "pcs", null!, new Dictionary<string, object?> { ["emuId"] = "e2" }, x: 500, y: 720),
                Node("p2b", "pcs", null!, new Dictionary<string, object?> { ["emuId"] = "e2" }, x: 600, y: 720),
                Node("p2c", "pcs", null!, new Dictionary<string, object?> { ["emuId"] = "e2" }, x: 700, y: 720)
            },
            Edges =
            {
                Edge("1", "p1a", "dc_pos", "dc1", "pos_t"), Edge("2", "p1a", "dc_neg", "dc1", "neg_t"),
                Edge("3", "p1b", "dc_pos", "dc1", "pos_t"), Edge("4", "p1b", "dc_neg", "dc1", "neg_t"),
                Edge("5", "p1c", "dc_pos", "dc1", "pos_t"), Edge("6", "p1c", "dc_neg", "dc1", "neg_t"),
                Edge("7", "b1a", "dc_pos", "dc1", "pos_b"), Edge("8", "b1a", "dc_neg", "dc1", "neg_b"),
                Edge("9", "b1b", "dc_pos", "dc1", "pos_b"), Edge("10", "b1b", "dc_neg", "dc1", "neg_b"),
                Edge("11", "b1c", "dc_pos", "dc1", "pos_b"), Edge("12", "b1c", "dc_neg", "dc1", "neg_b")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Equal(2, overlay!.EssUnits.Count);

        var u1 = overlay.EssUnits[0];
        Assert.Equal("EMU-1", u1.Name);
        Assert.Equal(3, u1.Pcs.Count);
        Assert.Equal(new[] { "PCS-1A", "PCS-1B", "PCS-1C" }, u1.Pcs.Select(p => p.Name).ToArray());
        // 共享 DC 母线时 BMS 不重复占用，按 X 顺序与 PCS 对齐
        Assert.Equal(new[] { "BMS-1A", "BMS-1B", "BMS-1C" }, u1.Bms.Select(b => b.Name).ToArray());
        Assert.Equal(new[] { 8, 10, 12 }, u1.Bms.Select(b => b.ClusterCount).ToArray());

        var u2 = overlay.EssUnits[1];
        Assert.Equal("EMU-2", u2.Name);
        Assert.Equal(3, u2.Pcs.Count);
        // 无标签 PCS 按 PCS-{单元号}{槽位} 命名；无连线 BMS 用默认配置补齐
        Assert.Equal(new[] { "PCS-2A", "PCS-2B", "PCS-2C" }, u2.Pcs.Select(p => p.Name).ToArray());
        Assert.Equal(3, u2.Bms.Count);
        Assert.Equal(new[] { "BMS-2A", "BMS-2B", "BMS-2C" }, u2.Bms.Select(b => b.Name).ToArray());

        // 无归属 PCS 的 EMU 跳过并提示
        Assert.Contains(overlay.Notes, n => n.Contains("EMU-空闲") && n.Contains("已跳过"));

        // 单元变取 EMU 参数，PCS 额定取首台 PCS
        Assert.Equal(6300, overlay.UnitTransformer!.RatedPower);
        Assert.Equal(1725, overlay.Pcs!.RatedPower);
        Assert.NotNull(overlay.Pcc);
        Assert.Equal(220000, overlay.Pcc!.NominalLineVoltage);
    }

    [Fact]
    public void Convert_orders_runtime_units_and_pcs_by_pcs_canvas_position_not_virtual_emu_position()
    {
        // 与现场工程相同的错位：EMU 虚拟节点按纵向散布，真正面向用户的四台 PCS 在主接线上
        // 从左到右排成一行，PCS/BMS 名称与画布位置一致。运行时编号必须跟 PCS 走。
        var project = new TopologyProject
        {
            Id = "p-pcs-order",
            Name = "PCS 画布顺序测试",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-01", x: -60, y: 240),
                Node("e2", "emu", "EMU-02", x: 140, y: 760),
                Node("e3", "emu", "EMU-03", x: 1100, y: 700),
                Node("e4", "emu", "EMU-04", x: 1040, y: 700),
                Node("p4", "pcs", "PCS-04", new Dictionary<string, object?> { ["emuId"] = "e4", ["name"] = "PCS-04" }, x: 820, y: 380),
                Node("p3", "pcs", "PCS-03", new Dictionary<string, object?> { ["emuId"] = "e3", ["name"] = "PCS-03" }, x: 640, y: 380),
                Node("p2", "pcs", "PCS-02", new Dictionary<string, object?> { ["emuId"] = "e2", ["name"] = "PCS-02" }, x: 440, y: 380),
                Node("p1", "pcs", "PCS-01", new Dictionary<string, object?> { ["emuId"] = "e1", ["name"] = "PCS-01" }, x: 260, y: 380),
                Node("b4", "bms", "BMS-04", new Dictionary<string, object?> { ["name"] = "BMS-04" }, x: 820, y: 520),
                Node("b3", "bms", "BMS-03", new Dictionary<string, object?> { ["name"] = "BMS-03" }, x: 640, y: 520),
                Node("b2", "bms", "BMS-02", new Dictionary<string, object?> { ["name"] = "BMS-02" }, x: 440, y: 520),
                Node("b1", "bms", "BMS-01", new Dictionary<string, object?> { ["name"] = "BMS-01" }, x: 260, y: 520)
            },
            Edges =
            {
                Edge("dc1", "p1", "dc_pos", "b1", "dc_pos"),
                Edge("dc2", "p2", "dc_pos", "b2", "dc_pos"),
                Edge("dc3", "p3", "dc_pos", "b3", "dc_pos"),
                Edge("dc4", "p4", "dc_pos", "b4", "dc_pos")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Equal(new[] { "EMU-01", "EMU-02", "EMU-03", "EMU-04" },
            overlay!.EssUnits.Select(u => u.Name).ToArray());
        Assert.Equal(new[] { "PCS-01", "PCS-02", "PCS-03", "PCS-04" },
            overlay.EssUnits.Select(u => u.Pcs[0].Name).ToArray());
        Assert.Equal(new[] { "BMS-01", "BMS-02", "BMS-03", "BMS-04" },
            overlay.EssUnits.Select(u => u.Bms[0].Name).ToArray());
    }

    [Fact]
    public void Convert_records_unit_breaker_and_ignores_legacy_meter_binding()
    {
        var project = new TopologyProject
        {
            Id = "p-bind",
            Name = "绑定测试",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("e2", "emu", "EMU-2", y: 700),
                Node("p1", "pcs", "PCS-1A", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 100, y: 720),
                Node("p2", "pcs", "PCS-2A", new Dictionary<string, object?> { ["emuId"] = "e2" }, x: 500, y: 720),
                Node("ub1", "ac_breaker", "单元断", new Dictionary<string, object?> { ["emuId"] = "e1" }),
                Node("um1", "ac_meter", "单元电表", new Dictionary<string, object?> { ["emuId"] = "e1" })
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Equal(2, overlay!.EssUnits.Count);

        var u1 = overlay.EssUnits[0];
        Assert.True(u1.HasUnitBreaker);
        Assert.Equal("单元断", u1.UnitBreakerName);
        Assert.False(u1.HasUnitMeter);
        Assert.Null(u1.UnitMeterName);

        // 未绑定设备的单元：Has*=false、名称为 null
        var u2 = overlay.EssUnits[1];
        Assert.False(u2.HasUnitBreaker);
        Assert.Null(u2.UnitBreakerName);
        Assert.False(u2.HasUnitMeter);
        Assert.Null(u2.UnitMeterName);

        // 旧 emuId 绑定不再产生单元表；且该表未接母线，不进入运行时。
        Assert.Empty(overlay.Meter!.Meters);
        Assert.Contains(overlay.Notes, n => n.Contains("单元电表") is false && n.Contains("单元断"));
        Assert.Contains(overlay.Notes, n => n.Contains("单元电表") || n.Contains("未接入可解析的 AC 母线"));
    }

    [Fact]
    public void Convert_maps_direction_and_collects_all_connected_meters()
    {
        var project = TopologyScaffold.BuildRadial(1, name: "多表方向");
        var pcc = project.Nodes.Single(n => n.TemplateId == "ac_meter");
        pcc.Parameters["direction"] = "Reverse";
        pcc.Parameters["isPccMeter"] = true; // 旧字段，应被忽略

        var bus35 = project.Nodes.First(n =>
            n.TemplateId == "ac_bus" && TopologyParamHelper.GetDouble(n.Parameters, "nominalVoltage") == 35000d);
        var branchMeter = Node("m35", "ac_meter", "35kV表",
            new Dictionary<string, object?>
            {
                ["ptPrimaryVoltage"] = 35000d,
                ["ctPrimaryCurrent"] = 2000d,
                ["direction"] = "Reverse",
                ["emuId"] = "legacy-emu",
                ["groupId"] = "legacy-group",
                ["isPccMeter"] = true
            }, x: 500, y: 620);
        project.Nodes.Add(branchMeter);
        foreach (var phase in new[] { "a", "b", "c" })
        {
            project.Edges.Add(Edge($"m35-{phase}", "m35", $"pt_{phase}", bus35.Id, $"{phase}2"));
        }

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);

        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        var meters = overlay!.Meter!.Meters;
        Assert.Equal(2, meters.Count);
        Assert.Equal(new[] { 1, 2 }, meters.Select(m => m.Index).ToArray());
        Assert.Equal(pcc.Id, meters[0].NodeId);
        Assert.Equal("m35", meters[1].NodeId);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, meters[0].SourceBusId);
        Assert.Equal(RuntimeBusIds.Station35, meters[1].SourceBusId);
        Assert.Equal(bus35.Id, meters[1].SourceTopologyBusId);
        Assert.Equal(35000d, meters[1].Pt.PrimaryLineVoltageV);
        Assert.All(meters, m => Assert.Equal(MeterDirection.Reverse, m.Direction));

        // 自动并网点只按接线位置判定：忽略接在 35kV 表上的旧 isPccMeter/emuId/groupId。
        Assert.Equal(pcc.Id, overlay.Meter.PccMeter.NodeId);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, overlay.Meter.PccMeter.SourceBusId);

        var unit = Assert.Single(overlay.EssUnits);
        Assert.False(unit.HasUnitMeter);
        Assert.Null(unit.UnitMeterName);
        Assert.Empty(unit.Groups.SelectMany(g => g.MeterNames));
    }

    [Fact]
    public void Convert_defaults_meter_direction_to_forward_when_parameter_missing()
    {
        var project = TopologyScaffold.BuildRadial(1, name: "缺省方向");
        var meter = project.Nodes.Single(n => n.TemplateId == "ac_meter");
        // 模拟旧工程：保存时没有 direction 字段
        meter.Parameters.Remove("direction");

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);

        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(MeterDirection.Forward, overlay!.Meter!.PccMeter.Direction);
        Assert.Equal(MeterDirection.Forward, Assert.Single(overlay.Meter.Meters).Direction);
    }

    /// <summary>EMU 内含 emu_group 节点：按 groupId 归集 PCS/断路器/电表生成 unit.Groups；组级绑定不占 EMU 级槽位。</summary>
    [Fact]
    public void Convert_builds_groups_when_emu_has_emu_group_nodes()
    {
        var project = new TopologyProject
        {
            Id = "p-group",
            Name = "分组测试",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("grpA", "emu_group", "分组A", new Dictionary<string, object?> { ["emuId"] = "e1" }, y: 700),
                Node("grpB", "emu_group", "分组B", new Dictionary<string, object?> { ["emuId"] = "e1" }, y: 750),
                Node("pA1", "pcs", "PCS-A1", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" }, x: 100, y: 720),
                Node("pA2", "pcs", "PCS-A2", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" }, x: 200, y: 720),
                Node("pB1", "pcs", "PCS-B1", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpB" }, x: 300, y: 720),
                Node("gb1", "ac_breaker", "组断A", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" }),
                Node("gm1", "ac_meter", "组表A", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" }),
                Node("gm2", "ac_meter", "组表A2", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" })
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        var u1 = Assert.Single(overlay!.EssUnits);

        // 组顺序按节点 Y 排序；组内 PCS 按 groupId 归集，扁平列表不重复持有
        Assert.Equal(2, u1.Groups.Count);
        Assert.Equal(new[] { "分组A", "分组B" }, u1.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "PCS-A1", "PCS-A2" }, u1.Groups[0].Pcs.Select(p => p.Name).ToArray());
        Assert.Single(u1.Groups[1].Pcs);
        Assert.Equal("PCS-B1", u1.Groups[1].Pcs[0].Name);
        Assert.Empty(u1.Pcs);
        Assert.Equal(3, u1.PcsCount);

        // 组级断路器写入组配置；电表已解耦为独立表计，不再产生组表镜像。
        Assert.Equal("组断A", u1.Groups[0].BreakerName);
        Assert.Empty(u1.Groups[0].MeterNames);
        Assert.Null(u1.Groups[1].BreakerName);
        Assert.Empty(u1.Groups[1].MeterNames);
        Assert.False(u1.HasUnitBreaker);
        Assert.False(u1.HasUnitMeter);

        // Notes 输出组结构摘要
        Assert.Contains(overlay.Notes, n => n.Contains("分组×2") && n.Contains("分组A: 支路×2") && n.Contains("分组B: 支路×1"));
    }

    /// <summary>EMU 有分组时，未选组的 PCS 归入合成「直挂」组，保证扁平展开不丢 PCS。</summary>
    [Fact]
    public void Convert_puts_ungrouped_pcs_into_direct_group_when_groups_present()
    {
        var project = new TopologyProject
        {
            Id = "p-direct",
            Name = "直挂测试",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("grpA", "emu_group", "分组A", new Dictionary<string, object?> { ["emuId"] = "e1" }, y: 700),
                Node("pA1", "pcs", "PCS-A1", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grpA" }, x: 100, y: 720),
                Node("pD1", "pcs", "PCS-D1", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 300, y: 720)
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        var u1 = Assert.Single(overlay!.EssUnits);

        Assert.Equal(2, u1.Groups.Count);
        Assert.Equal("直挂", u1.Groups[1].Name);
        Assert.Equal("PCS-D1", u1.Groups[1].Pcs[0].Name);
        Assert.Equal(2, u1.PcsCount);
    }

    [Fact]
    public void Convert_rejects_project_without_pcs_assigned_emu_or_pv_unit()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("g", "grid", "电网"),
                Node("e1", "emu", "EMU-无PCS"),
                Node("p1", "pcs", "PCS-未归属")
            }
        };
        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.False(validation.Ok);
        Assert.Null(overlay);
        Assert.Equal("NO_GENERATION_UNIT", validation.Code);
    }

    [Fact]
    public void Convert_accepts_project_with_only_pv_unit()
    {
        var project = new TopologyProject
        {
            Nodes = { Node("pv1", "pv_unit", "光伏单元-1") }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Empty(overlay!.EssUnits);
        Assert.Single(overlay.PvUnits);
        Assert.Equal("光伏单元-1", overlay.PvUnits[0].Name);
        Assert.Equal(4, overlay.PvUnits[0].InverterCount);
        Assert.Equal(320, overlay.PvUnits[0].InverterRatedPowerKw);
        Assert.Equal(35000, overlay.PvUnits[0].UnitXfPrimaryV);
        Assert.Contains(overlay.Notes, n => n.Contains("光伏单元") && n.Contains("已展开"));
        Assert.Contains("光伏单元", validation.Message);
        Assert.DoesNotContain("暂未展开", validation.Message);
        Assert.NotNull(overlay.UnitTransformer);
        Assert.Equal(35000, overlay.UnitTransformer!.PrimaryVoltage);
        Assert.Equal(690, overlay.UnitTransformer.SecondaryVoltage);
        Assert.NotNull(overlay.Pcs);
        Assert.Equal(320, overlay.Pcs!.RatedPower);
        Assert.False(overlay.EnableSvg);
    }

    [Fact]
    public void Convert_collapses_four_pv_branches_into_one_runtime_unit()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("u1", "pvu", "光伏单元-1", y: 10),
                Node("xf1", "transformer", "光伏箱变", new Dictionary<string, object?>
                {
                    ["pvuId"] = "u1",
                    ["primaryVoltage"] = 35000d,
                    ["secondaryVoltage"] = 690d,
                    ["ratedPowerKva"] = 1280d
                }, y: 0),
                Node("c1", "pv_pcs", "光伏PCS-1", new Dictionary<string, object?> { ["pvuId"] = "u1" }, x: 1, y: 20),
                Node("c2", "pv_pcs", "光伏PCS-2", new Dictionary<string, object?> { ["pvuId"] = "u1" }, x: 2, y: 20),
                Node("c3", "pv_pcs", "光伏PCS-3", new Dictionary<string, object?> { ["pvuId"] = "u1" }, x: 3, y: 20),
                Node("c4", "pv_pcs", "光伏PCS-4", new Dictionary<string, object?> { ["pvuId"] = "u1" }, x: 4, y: 20),
                Node("a1", "pv_array", "方阵-1", x: 1, y: 40),
                Node("a2", "pv_array", "方阵-2", x: 2, y: 40),
                Node("a3", "pv_array", "方阵-3", x: 3, y: 40),
                Node("a4", "pv_array", "方阵-4", x: 4, y: 40)
            },
            Edges =
            {
                Edge("d1", "c1", "dc_pos", "a1", "dc_pos"),
                Edge("d2", "c2", "dc_pos", "a2", "dc_pos"),
                Edge("d3", "c3", "dc_pos", "a3", "dc_pos"),
                Edge("d4", "c4", "dc_pos", "a4", "dc_pos")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Empty(overlay!.EssUnits);
        var unit = Assert.Single(overlay.PvUnits);
        Assert.Equal("光伏单元-1", unit.Name);
        Assert.Equal(4, unit.InverterCount);
        Assert.Equal(320, unit.InverterRatedPowerKw);
        Assert.Equal(1280, unit.UnitXfRatedKva);
        Assert.Equal(35000, unit.UnitXfPrimaryV);
        Assert.Equal(690, unit.UnitXfSecondaryV);
        Assert.Equal("TSM-NEG21C.20Q", unit.ModuleModel);
        Assert.Equal(16, unit.StringCount);
        Assert.Equal(30, unit.ModulesPerString);
        Assert.Equal(320, overlay.Pcs!.RatedPower);
        Assert.Contains(overlay.Notes, n => n.Contains("光伏单元") && n.Contains("已展开"));
    }

    [Fact]
    public void Convert_orders_pv_units_by_unit_number_before_canvas_position()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("top", "pvu", "靠上", new Dictionary<string, object?> { ["unitNumber"] = 2d }, x: 2000, y: 10),
                Node("left", "pvu", "靠左", new Dictionary<string, object?> { ["unitNumber"] = 1d }, x: 100, y: 900),
                Node("topXf", "transformer", "上箱变", new Dictionary<string, object?>
                {
                    ["pvuId"] = "top",
                    ["primaryVoltage"] = 35000d,
                    ["secondaryVoltage"] = 690d,
                    ["ratedPowerKva"] = 1280d
                }),
                Node("leftXf", "transformer", "左箱变", new Dictionary<string, object?>
                {
                    ["pvuId"] = "left",
                    ["primaryVoltage"] = 35000d,
                    ["secondaryVoltage"] = 690d,
                    ["ratedPowerKva"] = 1280d
                }),
                Node("topPcs", "pv_pcs", "上PCS", new Dictionary<string, object?> { ["pvuId"] = "top" }, x: 2000, y: 40),
                Node("leftPcs", "pv_pcs", "左PCS", new Dictionary<string, object?> { ["pvuId"] = "left" }, x: 100, y: 940),
                Node("topArray", "pv_array", "上方阵", x: 2000, y: 80),
                Node("leftArray", "pv_array", "左方阵", x: 100, y: 980)
            },
            Edges =
            {
                Edge("d1", "topPcs", "dc_pos", "topArray", "dc_pos"),
                Edge("d2", "leftPcs", "dc_pos", "leftArray", "dc_pos")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(new[] { "靠左", "靠上" }, overlay!.PvUnits.Select(u => u.Name).ToArray());
    }

    [Fact]
    public void Convert_enables_svg_from_the_single_node()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("pv1", "pv_unit", "光伏单元-1"),
                Node("svg1", "svg", "站用SVG", new Dictionary<string, object?> { ["ratedCapacityKvar"] = 8000d })
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.True(overlay!.EnableSvg);
        Assert.Equal(8000, overlay.SvgRatedCapacityKvar);
        Assert.Contains(overlay.Notes, n => n.Contains("站用SVG") && n.Contains("8000"));
    }

    [Fact]
    public void Convert_rejects_a_second_svg()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("pv1", "pv_unit", "光伏单元-1"),
                Node("svg1", "svg", "SVG-1"),
                Node("svg2", "svg", "SVG-2")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.False(validation.Ok);
        Assert.Null(overlay);
        Assert.Equal("SVG_DUPLICATE", validation.Code);
    }

    [Fact]
    public void ConvertForApply_rejects_project_without_main_breaker()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "Unit-A"),
                Node("p1", "pcs", "PCS-1A", new Dictionary<string, object?> { ["emuId"] = "e1" })
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.False(validation.Ok);
        Assert.Null(overlay);
        Assert.Equal("NEED_MAIN_BREAKER", validation.Code);
    }

    [Fact]
    public void Convert_keeps_ess_units_and_notes_pv_units()
    {
        var project = new TopologyProject
        {
            Nodes =
            {
                Node("e1", "emu", "Unit-A"),
                Node("p1", "pcs", "PCS-1A", new Dictionary<string, object?> { ["emuId"] = "e1" }),
                Node("pv1", "pv_unit", "光伏单元-1")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Single(overlay!.EssUnits);
        Assert.Single(overlay.PvUnits);
        Assert.Equal("光伏单元-1", overlay.PvUnits[0].Name);
        Assert.Contains(overlay.Notes, n => n.Contains("光伏单元") && n.Contains("已展开"));
    }

    [Theory]
    [InlineData(null, 200d)]
    [InlineData(100d, 100d)]
    [InlineData(0d, 0d)]
    public void Convert_reads_pv_inverter_rated_reactive_power(double? configured, double expected)
    {
        var parameters = new Dictionary<string, object?>(TopologyTemplates.Get("pv_unit")!.DefaultParameters)
        {
            ["inverterRatedPowerKw"] = 200d
        };
        if (configured.HasValue)
            parameters["inverterRatedReactivePowerKvar"] = configured.Value;
        var project = new TopologyProject
        {
            Nodes =
            {
                new TopologyNode { Id = "pv1", TemplateId = "pv_unit", Parameters = parameters }
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(expected, overlay!.PvUnits[0].InverterRatedReactivePowerKvar);
    }

    [Fact]
    public void Convert_reads_pv_unit_inverter_count_from_node_parameters()
    {
        var parameters = new Dictionary<string, object?>(TopologyTemplates.Get("pv_unit")!.DefaultParameters)
        {
            ["inverterCount"] = 20d,
            ["unitXfRatedKva"] = 6400d,
            ["unitXfNoLoadLossW"] = 150d,
            ["unitXfLoadLossW"] = 320d
        };
        var project = new TopologyProject
        {
            Nodes =
            {
                new TopologyNode
                {
                    Id = "pv1", TemplateId = "pv_unit", Label = "PV-A",
                    Parameters = parameters
                }
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.Equal(20, overlay!.PvUnits[0].InverterCount);
        Assert.Equal(6400, overlay.PvUnits[0].UnitXfRatedKva);
        Assert.Equal(150, overlay.PvUnits[0].UnitXfNoLoadLossW);
        Assert.Equal(320, overlay.PvUnits[0].UnitXfLoadLossW);
        Assert.Equal("TSM-NEG21C.20Q", overlay.PvUnits[0].ModuleModel);
        Assert.Equal(0, overlay.PvUnits[0].GroundAlbedo);
        Assert.Equal(0, overlay.PvUnits[0].OperatingYears);
    }

    [Fact]
    public void Convert_rejects_unknown_pv_module_model()
    {
        var parameters = new Dictionary<string, object?>(TopologyTemplates.Get("pv_unit")!.DefaultParameters)
        {
            ["moduleModel"] = "NO-SUCH"
        };
        var project = new TopologyProject
        {
            Nodes =
            {
                new TopologyNode
                {
                    Id = "pv1", TemplateId = "pv_unit", Label = "PV-A",
                    Parameters = parameters
                }
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.False(validation.Ok);
        Assert.Equal("PV_UNKNOWN_MODULE", validation.Code);
        Assert.Null(overlay);
    }

    [Fact]
    public void ConvertForApply_accepts_pv_only_scaffold()
    {
        var project = TopologyScaffold.BuildRadial(emuCount: 0, name: "pv-apply", pvCount: 2);
        var (overlay, validation) = TopologyRuntimeConverter.ConvertForApply(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Empty(overlay!.EssUnits);
        Assert.Equal(2, overlay.PvUnits.Count);
    }

    [Fact]
    public void Convert_writes_pcc_meter_source_bus_from_connected_ac_bus()
    {
        var project = TopologyScaffold.BuildRadial(emuCount: 1);
        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay!.Meter);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, overlay.Meter!.PccMeter.SourceBusId);
        var onlyMeter = Assert.Single(overlay.Meter.Meters);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, onlyMeter.SourceBusId);
        Assert.Equal(onlyMeter.NodeId, overlay.Meter.PccMeter.NodeId);
        Assert.True(overlay.Transformer!.Present);
        Assert.Contains(overlay.Notes, n => n.Contains("电表「") && n.Contains(RuntimeBusIds.AfterMainBreaker));
    }

    [Fact]
    public void Convert_assigns_pcs_to_split_transformer_ears_by_wiring()
    {
        var project = new TopologyProject
        {
            Id = "split",
            Name = "双耳",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("split", "split_transformer", "双耳1", new Dictionary<string, object?> { ["emuId"] = "e1" }),
                Node("busL", "ac_bus", "左690", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("busR", "ac_bus", "右690", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("pL", "pcs", "PCS-L", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 100, y: 720),
                Node("pR", "pcs", "PCS-R", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 200, y: 720)
            },
            Edges =
            {
                Edge("1", "split", "ear_l_a", "busL", "a"),
                Edge("2", "split", "ear_r_a", "busR", "a"),
                Edge("3", "pL", "ac_a", "busL", "a2"),
                Edge("4", "pR", "ac_a", "busR", "a2")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        var unit = overlay!.EssUnits[0];
        Assert.NotNull(unit.SplitTransformer);
        Assert.True(unit.SplitTransformer!.Present);
        Assert.Equal("双耳1", unit.SplitTransformer.Name);
        Assert.Equal(new[] { 0 }, unit.SplitTransformer.LeftEarPcsIndices);
        Assert.Equal(new[] { 1 }, unit.SplitTransformer.RightEarPcsIndices);
        Assert.Single(unit.SplitTransformers);
        Assert.Equal(690d, overlay.UnitTransformer!.SecondaryVoltage);
        Assert.Equal(690d, overlay.Pcs!.AcVoltageNominal);
    }

    [Fact]
    public void Convert_split_ear_indices_follow_group_flatten_order_not_canvas_xy()
    {
        var project = new TopologyProject
        {
            Id = "split-groups",
            Name = "分组双耳",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("grp1", "emu_group", "组1", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 0, y: 100),
                Node("grp2", "emu_group", "组2", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 0, y: 200),
                Node("split", "split_transformer", "双耳1", new Dictionary<string, object?> { ["emuId"] = "e1" }),
                Node("busL", "ac_bus", "左690", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("busR", "ac_bus", "右690", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("p1L", "pcs", "G1-L", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grp1" }, x: 100, y: 100),
                Node("p2L", "pcs", "G2-L", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grp2" }, x: 100, y: 200),
                Node("p1R", "pcs", "G1-R", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grp1" }, x: 200, y: 100),
                Node("p2R", "pcs", "G2-R", new Dictionary<string, object?> { ["emuId"] = "e1", ["groupId"] = "grp2" }, x: 200, y: 200)
            },
            Edges =
            {
                Edge("1", "split", "ear_l_a", "busL", "a"),
                Edge("2", "split", "ear_r_a", "busR", "a"),
                Edge("3", "p1L", "ac_a", "busL", "a2"),
                Edge("4", "p1R", "ac_a", "busL", "b2"),
                Edge("5", "p2L", "ac_a", "busR", "a2"),
                Edge("6", "p2R", "ac_a", "busR", "b2")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        var unit = overlay!.EssUnits[0];
        Assert.Equal(new[] { "G1-L", "G1-R" }, unit.Groups[0].Pcs.Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "G2-L", "G2-R" }, unit.Groups[1].Pcs.Select(p => p.Name).ToArray());
        Assert.Equal(new[] { 0, 1 }, unit.SplitTransformer!.LeftEarPcsIndices);
        Assert.Equal(new[] { 2, 3 }, unit.SplitTransformer.RightEarPcsIndices);
    }

    [Fact]
    public void Convert_two_split_transformers_on_same_emu_keep_separate_pcs()
    {
        var project = new TopologyProject
        {
            Id = "two-split",
            Name = "两台双耳",
            Nodes =
            {
                Node("g1", "grid", "电网"),
                Node("e1", "emu", "EMU-1", y: 600),
                Node("s0", "split_transformer", "箱变0", new Dictionary<string, object?> { ["emuId"] = "e1" }, y: 100),
                Node("s1", "split_transformer", "箱变1", new Dictionary<string, object?> { ["emuId"] = "e1" }, y: 200),
                Node("b0L", "ac_bus", "0左", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("b0R", "ac_bus", "0右", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("b1L", "ac_bus", "1左", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("b1R", "ac_bus", "1右", new Dictionary<string, object?> { ["nominalVoltage"] = 690d }),
                Node("p0", "pcs", "PCS-0", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 100),
                Node("p1", "pcs", "PCS-1", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 200),
                Node("p2", "pcs", "PCS-2", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 300),
                Node("p3", "pcs", "PCS-3", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 400)
            },
            Edges =
            {
                Edge("1", "s0", "ear_l_a", "b0L", "a"),
                Edge("2", "s0", "ear_r_a", "b0R", "a"),
                Edge("3", "s1", "ear_l_a", "b1L", "a"),
                Edge("4", "s1", "ear_r_a", "b1R", "a"),
                Edge("5", "p0", "ac_a", "b0L", "a2"),
                Edge("6", "p1", "ac_a", "b0R", "a2"),
                Edge("7", "p2", "ac_a", "b1L", "a2"),
                Edge("8", "p3", "ac_a", "b1R", "a2")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);
        Assert.True(validation.Ok, validation.Message);
        var unit = overlay!.EssUnits[0];
        Assert.Equal(2, unit.SplitTransformers.Count);
        Assert.Equal("箱变0", unit.SplitTransformer!.Name);
        Assert.Equal(new[] { 0 }, unit.SplitTransformers[0].LeftEarPcsIndices);
        Assert.Equal(new[] { 1 }, unit.SplitTransformers[0].RightEarPcsIndices);
        Assert.Equal(new[] { 2 }, unit.SplitTransformers[1].LeftEarPcsIndices);
        Assert.Equal(new[] { 3 }, unit.SplitTransformers[1].RightEarPcsIndices);
    }

    [Fact]
    public void Convert_two_station_transformers_builds_two_sections_and_maps_meters_load_and_units()
    {
        var project = new TopologyProject
        {
            Id = "two-station-xfmr",
            Name = "双主变分列",
            Nodes =
            {
                Node("g", "grid", "电网", x: 100, y: 0),
                Node("mb", "ac_breaker", "主断路器", new Dictionary<string, object?> { ["isMainBreaker"] = true }, x: 100, y: 80),
                Node("bus220", "ac_bus", "220kV 母线", new Dictionary<string, object?> { ["nominalVoltage"] = 220000d }, x: 100, y: 160),
                Node("t1", "transformer", "主变1", new Dictionary<string, object?>
                {
                    ["primaryVoltage"] = 220000d, ["secondaryVoltage"] = 35000d, ["ratedPowerKva"] = 31500d
                }, x: 60, y: 100),
                Node("t2", "transformer", "主变2", new Dictionary<string, object?>
                {
                    ["primaryVoltage"] = 220000d, ["secondaryVoltage"] = 35000d, ["ratedPowerKva"] = 31500d
                }, x: 240, y: 300),
                Node("bus35a", "ac_bus", "35kV I段", new Dictionary<string, object?> { ["nominalVoltage"] = 35000d }, x: 60, y: 220),
                Node("bus35b", "ac_bus", "35kV II段", new Dictionary<string, object?> { ["nominalVoltage"] = 35000d }, x: 240, y: 420),
                Node("e1", "emu", "EMU-1", y: 500, x: 60),
                Node("e2", "emu", "EMU-2", y: 500, x: 240),
                Node("p1", "pcs", "PCS-1", new Dictionary<string, object?> { ["emuId"] = "e1" }, x: 60, y: 600),
                Node("p2", "pcs", "PCS-2", new Dictionary<string, object?> { ["emuId"] = "e2" }, x: 240, y: 600),
                Node("ut1", "transformer", "单元变1", new Dictionary<string, object?>
                {
                    ["emuId"] = "e1", ["primaryVoltage"] = 35000d, ["secondaryVoltage"] = 690d
                }, x: 60, y: 300),
                Node("ut2", "transformer", "单元变2", new Dictionary<string, object?>
                {
                    ["emuId"] = "e2", ["primaryVoltage"] = 35000d, ["secondaryVoltage"] = 690d
                }, x: 240, y: 500),
                Node("load", "load", "220kV 站用负载", new Dictionary<string, object?>
                {
                    ["activePowerKw"] = -100d, ["reactivePowerKvar"] = -20d
                }, x: 100, y: 240),
                Node("m220", "ac_meter", "220kV 表", new Dictionary<string, object?> { ["ptPrimaryVoltage"] = 220000d }, x: 100, y: 180),
                Node("m35a", "ac_meter", "35kV I段表", new Dictionary<string, object?> { ["ptPrimaryVoltage"] = 35000d }, x: 60, y: 240),
                Node("m35b", "ac_meter", "35kV II段表", new Dictionary<string, object?> { ["ptPrimaryVoltage"] = 35000d }, x: 240, y: 440)
            },
            Edges =
            {
                Edge("e1", "g", "a", "mb", "a"),
                Edge("e2", "mb", "a2", "bus220", "a"),
                Edge("e3", "bus220", "a2", "t1", "pri_a"),
                Edge("e4", "bus220", "b2", "t2", "pri_a"),
                Edge("e5", "t1", "sec_a", "bus35a", "a"),
                Edge("e6", "t2", "sec_a", "bus35b", "a"),
                Edge("e7", "bus35a", "a2", "ut1", "pri_a"),
                Edge("e8", "ut1", "sec_a", "p1", "ac_a"),
                Edge("e9", "bus35b", "a2", "ut2", "pri_a"),
                Edge("e10", "ut2", "sec_a", "p2", "ac_a"),
                Edge("e11", "bus220", "c2", "load", "a"),
                Edge("e12", "bus220", "a2", "m220", "pt_a"),
                Edge("e13", "bus35a", "a2", "m35a", "pt_a"),
                Edge("e14", "bus35b", "a2", "m35b", "pt_a")
            }
        };

        var (overlay, validation) = TopologyRuntimeConverter.Convert(project);

        Assert.True(validation.Ok, validation.Message);
        Assert.NotNull(overlay);
        Assert.Equal(2, overlay!.StationSections.Count);
        Assert.Equal(new[] { RuntimeBusIds.Station35, RuntimeBusIds.StationSection(1) },
            overlay.StationSections.Select(s => s.BusId).ToArray());
        Assert.Equal(new[] { "t1", "t2" }, overlay.StationSections.Select(s => s.TransformerNodeId).ToArray());
        Assert.Equal(35000, overlay.StationSections[0].Transformer.SecondaryVoltage);
        Assert.Equal(35000, overlay.StationSections[1].Transformer.SecondaryVoltage);

        Assert.Equal(new[] { 0, 1 }, overlay.EssUnits.Select(u => u.StationSectionIndex).ToArray());
        Assert.Equal("BUS_AFTER_MAIN_BRK", overlay.Load!.SourceBusId);

        var meters = overlay.Meter!.Meters.ToDictionary(m => m.NodeId);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, meters["m220"].SourceBusId);
        Assert.Equal(RuntimeBusIds.Station35, meters["m35a"].SourceBusId);
        Assert.Equal(RuntimeBusIds.StationSection(1), meters["m35b"].SourceBusId);
    }
}
