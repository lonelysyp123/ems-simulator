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

        Assert.Equal(431, pointMap.RawMaps[0].Length);
        Assert.Equal(126, pointMap.DataMaps.Count);
        Assert.Equal(143, pointMap.ControlMaps.Count);
        Assert.Equal(920, pointMap.RackDataMaps.Count);
        Assert.Equal(920, pointMap.RackParamModelLookup.Count);

        var bankFirst = pointMap.DataMaps[0];
        Assert.Equal(4, bankFirst.FunctionCode);
        Assert.Equal(1, bankFirst.Address);
        Assert.Equal("yc1", bankFirst.ParamName);
        Assert.Equal("u16", bankFirst.Type);
        Assert.Equal(16, bankFirst.Size);
        Assert.Equal(10, bankFirst.Scale);
        Assert.Equal("电池簇电压", bankFirst.Description);
        Assert.StartsWith("yx", pointMap.RawMaps[0].First(e => e.FunctionCode == 2).ParamName);
        Assert.StartsWith("yt", pointMap.ControlMaps.First(e => e.Address == 1).ParamName);
        Assert.StartsWith("yk", pointMap.ControlMaps.First(e => e.Address == 96).ParamName);

        var totalSoc = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 3);
        Assert.Equal(3, totalSoc.Address);
        Assert.Equal("u16", totalSoc.Type);
        Assert.Equal("yc3", totalSoc.ParamName);
        Assert.Contains("BatteryStacks[0].SOC", pointMap.ParamModelLookup[totalSoc.ParamName].Arg1);
        var current = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 2);
        Assert.Equal(10, current.Scale);
        Assert.Equal(16000, current.Offset);
        Assert.Contains("BatteryStacks[0].Current", pointMap.ParamModelLookup[current.ParamName].Arg1);
        var maxTemp = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 12);
        Assert.Equal(10, maxTemp.Scale);
        Assert.Equal(400, maxTemp.Offset);
        Assert.Contains("BatteryStacks[0].MaxCellTemp", pointMap.ParamModelLookup[maxTemp.ParamName].Arg1);
        var backupCurrent = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 69);
        Assert.Equal(16000, backupCurrent.Offset);
        Assert.Contains("BatteryStacks[0].Current", pointMap.ParamModelLookup[backupCurrent.ParamName].Arg1);
        var hvBoxTemp = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 169);
        Assert.Equal(1, hvBoxTemp.Scale);
        Assert.Equal(40, hvBoxTemp.Offset);
        Assert.Contains("HVB1Temp", pointMap.ParamModelLookup[hvBoxTemp.ParamName].Arg1);
        var maxTempPack = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 13);
        Assert.Equal(1, maxTempPack.Scale);
        Assert.Equal(1, maxTempPack.Offset);
        Assert.Contains("MaxCellTempPackId", pointMap.ParamModelLookup[maxTempPack.ParamName].Arg1);
        var minVoltageCell = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 26);
        Assert.Equal(1, minVoltageCell.Scale);
        Assert.Equal(1, minVoltageCell.Offset);
        Assert.Contains("MinCellVoltageCellId", pointMap.ParamModelLookup[minVoltageCell.ParamName].Arg1);
        var maxChargeCurrent = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 150);
        Assert.Equal(10, maxChargeCurrent.Scale);
        Assert.Equal(0, maxChargeCurrent.Offset);
        Assert.Contains("MaxChargeCurrent", pointMap.ParamModelLookup[maxChargeCurrent.ParamName].Arg1);
        var maxDischargePower = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 153);
        Assert.Equal(10, maxDischargePower.Scale);
        Assert.Contains("MaxDischargePower", pointMap.ParamModelLookup[maxDischargePower.ParamName].Arg1);
        var availableDischarge = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 146);
        Assert.Equal(10, availableDischarge.Scale);
        Assert.Contains("AvailableDischargeCapacity", pointMap.ParamModelLookup[availableDischarge.ParamName].Arg1);
        var alarm150 = pointMap.RawMaps[0].First(e => e.FunctionCode == 2 && e.Address == 150);
        Assert.Equal("0", alarm150.ModelSim);

        var diWord = pointMap.DataMaps.Single(e => e.FunctionCode == 4 && e.Address == 9);
        Assert.Equal("u16", diWord.Type);
        Assert.Contains("DI状态字", diWord.Description);
        Assert.Contains("bit0=DI1总正继电器反馈", diWord.Description);
        Assert.Contains("bit7=DI8户外柜气溶胶状态", diWord.Description);
        Assert.Single(pointMap.DataMaps.Where(e => e.FunctionCode == 4 && e.Address == 10));
        Assert.Single(pointMap.DataMaps.Where(e => e.FunctionCode == 4 && e.Address == 73));

        var doControl = pointMap.ControlMaps.Single(e => e.FunctionCode == 16 && e.Address == 101);
        Assert.Contains("DO控制字", doControl.Description);
        Assert.Contains("bit7=DO8控制", doControl.Description);
        var powerCommand = pointMap.ControlMaps.Single(e => e.FunctionCode == 16 && e.Address == 100);
        Assert.Contains("85=上电", powerCommand.Description);
        Assert.Contains("170=下电", powerCommand.Description);

        var energy = pointMap.DataMaps.First(e => e.FunctionCode == 4 && e.Address == 59);
        Assert.Equal(59, energy.Address);
        Assert.Equal("u32", energy.Type);
        Assert.Equal(32, energy.Size);
        Assert.Equal(16, pointMap.ControlMaps.First(e => e.Address == 98).FunctionCode);
        var alarm = pointMap.RawMaps[0].First(e => e.FunctionCode == 2 && e.Address == 1);
        Assert.Equal(2, alarm.FunctionCode);
        Assert.Equal("bool", alarm.Type);
        Assert.Equal(1, alarm.Size);
        Assert.Equal(266, pointMap.RawMaps[0][^1].Address);
        Assert.Equal("yc126", pointMap.RawMaps[0][^1].ParamName);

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
