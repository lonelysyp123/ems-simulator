using EssSimulator.DataExchange.Catalog;
using EssSimulator.DataExchange.Config;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

public class BmsPointCatalogLoaderTests
{
    /// <summary>
    /// common 版点表绝对路径。根目录 bms_bank.csv 可能随交付版本切换（如 LC 版），
    /// 本测试固定验证 pointmaps/models/bms/standard 版本（原 pointmaps/common），不能依赖复制到 bin 的运行时点表。
    /// </summary>
    private static string CommonBankCsvPath
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.sln")))
                    return Path.Combine(dir.FullName, "pointmaps", "models", "bms", "standard", "bms_bank.csv");
                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("找不到仓库根目录");
        }
    }

    private static string GtBankCsvPath
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.sln")))
                    return Path.Combine(dir.FullName, "pointmaps", "models", "bms", "gt", "bms_bank.csv");
                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("找不到仓库根目录");
        }
    }

    [Fact]
    public void FromPointMap_simBms1_HasGridConnectControlForYt0()
    {
        var pointMap = new ModbusPointMap(CommonBankCsvPath, "simBms1", clusterCount: 12);
        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simBms1", new DataExchangeOptions());

        var yt0 = catalog.ControlPoints.First(p => p.ParamName == "yt0");
        Assert.Equal(1000, yt0.Entry.Address);
        Assert.Equal("u16", yt0.Entry.Type);
        Assert.Equal("bms1", yt0.Target.RootKey);
        Assert.Equal("BatteryStacks[0].GridConnectCommand", yt0.Target.PropertyPath);
        Assert.Equal(ControlSemantics.Pulse, yt0.Semantics);
        Assert.Equal(ControlEffectId.BmsApplyLinkCommands, yt0.Effect);

        Assert.True(catalog.RackTelemetryPoints.Count > 10);
        Assert.Contains("rackId", catalog.RackTelemetryPoints[0].BindingPathTemplate, StringComparison.Ordinal);
        Assert.StartsWith("bms1.", catalog.RackTelemetryPoints[0].BindingPathTemplate, StringComparison.Ordinal);
    }

    [Fact]
    public void FromPointMap_IncludesRackControlThresholds()
    {
        var pointMap = new ModbusPointMap(CommonBankCsvPath, "simBms1", clusterCount: 12);
        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simBms1");

        Assert.NotEmpty(catalog.RackControlPoints);
        // standard 完整版 rack 点表中，单体过压三级报警门限为 yt0（地址 40000）
        var threshold = catalog.FindRackControl("yt0");
        Assert.NotNull(threshold);
        Assert.Contains("Thresholds.CellOvervoltageThreshold1", threshold!.BindingPathTemplate);
        Assert.Equal(
            "bms1.BatteryStacks[0].Cluseter[0].Thresholds.CellOvervoltageThreshold1",
            threshold.ResolvePath(0));
    }

    [Fact]
    public void GtModel_Loads_260_Cell_Voltage_Temp_Soc_Soh_RackBlock()
    {
        var pointMap = new ModbusPointMap(GtBankCsvPath, "simBms1", clusterCount: 1);

        Assert.Empty(pointMap.DataMaps);
        Assert.Equal(920, pointMap.RackDataMaps.Count);
        Assert.Equal(920, pointMap.RackParamModelLookup.Count);

        var first = pointMap.RackDataMaps[0];
        Assert.Equal(4, first.FunctionCode);
        Assert.Equal(1000, first.Address);
        Assert.Equal("int16", first.Type);
        Assert.Equal(16, first.Size);
        Assert.Equal(1000, first.Scale);
        Assert.Equal("单体电压1", first.Description);

        Assert.Contains("CellVoltages[0]", pointMap.RackParamModelLookup["rack1"].Arg1);
        Assert.Contains("CellVoltages[99]", pointMap.RackParamModelLookup["rack100"].Arg1);
        Assert.Contains("CellVoltages[100]", pointMap.RackParamModelLookup["rack101"].Arg1);
        Assert.Contains("CellVoltages[259]", pointMap.RackParamModelLookup["rack260"].Arg1);

        Assert.Equal(2000, pointMap.RackDataMaps.First(e => e.ParamName == "rack261").Address);
        Assert.Equal(2100, pointMap.RackDataMaps.First(e => e.ParamName == "rack361").Address);
        Assert.Equal(500, pointMap.RackDataMaps.First(e => e.ParamName == "rack391").Address);
        Assert.Equal(3000, pointMap.RackDataMaps.First(e => e.ParamName == "rack401").Address);
        Assert.Equal(4000, pointMap.RackDataMaps.First(e => e.ParamName == "rack661").Address);
        Assert.Equal(4259, pointMap.RackDataMaps[^1].Address);

        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simBms1");
        Assert.Equal(920, catalog.RackTelemetryPoints.Count);
        Assert.Empty(catalog.RackControlPoints);
        Assert.Contains("rackId", catalog.RackTelemetryPoints[0].BindingPathTemplate, StringComparison.Ordinal);
        Assert.Contains("Measurements.SOC", catalog.RackTelemetryPoints.First(p => p.ParamName == "rack401").BindingPathTemplate);
        Assert.Contains("Measurements.SOH", catalog.RackTelemetryPoints.First(p => p.ParamName == "rack661").BindingPathTemplate);
    }
}
