using EssSimulator.DataExchange.Catalog;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssSimModelApi.EnergyManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

/// <summary>英博 PCS yb 点表：地址、类型、报警字合并与核心绑定。</summary>
public class YbPcsPointMapTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("找不到仓库根目录");
    }

    private static string EmuCsvPath =>
        Path.Combine(FindRepoRoot(), "pointmaps", "models", "emu", "yb", "emu.csv");

    [Fact]
    public void Yb_is_discovered_as_emu_model()
    {
        var types = DeviceModelRegistry.ListTypes(FindRepoRoot());
        var emu = types.Single(t => t.Id == "emu");
        Assert.Contains("yb", emu.Models.Select(m => m.Id));
    }

    [Fact]
    public void Yb_has_full_point_table_and_core_bindings()
    {
        var pointMap = new ModbusPointMap(EmuCsvPath, "simEmu1");

        Assert.Equal(157, pointMap.RawMaps[0].Length);
        Assert.Equal(90, pointMap.DataMaps.Count);
        Assert.Equal(54, pointMap.ControlMaps.Count);

        var voltage = pointMap.DataMaps.First(e => e.Address == 201);
        Assert.Equal("yc1", voltage.ParamName);
        Assert.Equal(10, voltage.Scale);
        Assert.Contains("LineVoltageAB", pointMap.ParamModelLookup["yc1"].Arg1);

        var phaseA = pointMap.DataMaps.First(e => e.Address == 208);
        Assert.Equal(-10, phaseA.Scale);
        Assert.Contains("PhaseAActivePower", pointMap.ParamModelLookup[phaseA.ParamName].Arg1);
        var phaseB = pointMap.DataMaps.First(e => e.Address == 209);
        Assert.Contains("PhaseBActivePower", pointMap.ParamModelLookup[phaseB.ParamName].Arg1);
        var phaseC = pointMap.DataMaps.First(e => e.Address == 210);
        Assert.Contains("PhaseCActivePower", pointMap.ParamModelLookup[phaseC.ParamName].Arg1);

        var reactiveA = pointMap.DataMaps.First(e => e.Address == 212);
        Assert.Equal(-10, reactiveA.Scale);
        Assert.Contains("PhaseAReactivePower", pointMap.ParamModelLookup[reactiveA.ParamName].Arg1);
        var reactiveB = pointMap.DataMaps.First(e => e.Address == 213);
        Assert.Contains("PhaseBReactivePower", pointMap.ParamModelLookup[reactiveB.ParamName].Arg1);
        var reactiveC = pointMap.DataMaps.First(e => e.Address == 214);
        Assert.Contains("PhaseCReactivePower", pointMap.ParamModelLookup[reactiveC.ParamName].Arg1);

        var apparentA = pointMap.DataMaps.First(e => e.Address == 216);
        Assert.Equal(10, apparentA.Scale);
        Assert.Contains("PhaseAApparentPower", pointMap.ParamModelLookup[apparentA.ParamName].Arg1);
        var apparentB = pointMap.DataMaps.First(e => e.Address == 217);
        Assert.Contains("PhaseBApparentPower", pointMap.ParamModelLookup[apparentB.ParamName].Arg1);
        var apparentC = pointMap.DataMaps.First(e => e.Address == 218);
        Assert.Contains("PhaseCApparentPower", pointMap.ParamModelLookup[apparentC.ParamName].Arg1);

        var pfA = pointMap.DataMaps.First(e => e.Address == 220);
        Assert.Equal(1000, pfA.Scale);
        Assert.Contains("PhaseAPowerFactor", pointMap.ParamModelLookup[pfA.ParamName].Arg1);
        var pfB = pointMap.DataMaps.First(e => e.Address == 221);
        Assert.Contains("PhaseBPowerFactor", pointMap.ParamModelLookup[pfB.ParamName].Arg1);
        var pfC = pointMap.DataMaps.First(e => e.Address == 222);
        Assert.Contains("PhaseCPowerFactor", pointMap.ParamModelLookup[pfC.ParamName].Arg1);

        var dcCharge = pointMap.DataMaps.First(e => e.Address == 234);
        Assert.Equal(1000, dcCharge.Scale);
        Assert.Contains("DcTotalChargeEnergy", pointMap.ParamModelLookup[dcCharge.ParamName].Arg1);
        var dcDischarge = pointMap.DataMaps.First(e => e.Address == 236);
        Assert.Contains("DcTotalDischargeEnergy", pointMap.ParamModelLookup[dcDischarge.ParamName].Arg1);

        var pcs = new PcsData();
        PcsMapper.MapPcsState(new PcsState
        {
            ActivePower = 300,
            ReactivePower = 150,
            DcTotalChargeEnergy = 12.3,
            DcTotalDischargeEnergy = 4.5
        }, pcs, null);
        Assert.Equal(100f, pcs.PhaseAActivePower, precision: 3);
        Assert.Equal(100f, pcs.PhaseBActivePower, precision: 3);
        Assert.Equal(100f, pcs.PhaseCActivePower, precision: 3);
        Assert.Equal(50f, pcs.PhaseAReactivePower, precision: 3);
        Assert.Equal(50f, pcs.PhaseBReactivePower, precision: 3);
        Assert.Equal(50f, pcs.PhaseCReactivePower, precision: 3);
        Assert.Equal(pcs.ApparentPower / 3f, pcs.PhaseAApparentPower, precision: 3);
        Assert.Equal(pcs.ApparentPower / 3f, pcs.PhaseBApparentPower, precision: 3);
        Assert.Equal(pcs.ApparentPower / 3f, pcs.PhaseCApparentPower, precision: 3);
        Assert.Equal(pcs.PowerFactor, pcs.PhaseAPowerFactor, precision: 5);
        Assert.Equal(pcs.PowerFactor, pcs.PhaseBPowerFactor, precision: 5);
        Assert.Equal(pcs.PowerFactor, pcs.PhaseCPowerFactor, precision: 5);
        Assert.Equal(12.3f, pcs.DcTotalChargeEnergy, precision: 3);
        Assert.Equal(4.5f, pcs.DcTotalDischargeEnergy, precision: 3);

        var alarm = pointMap.RawMaps[0].First(e => e.FunctionCode == 4 && e.Address == 609);
        Assert.Equal("yx1", alarm.ParamName);
        Assert.Contains("bit0=硬件故障-A 相硬件过流", alarm.Description);
        Assert.Contains("bit15=硬件故障-环境过温故障", alarm.Description);

        var start = pointMap.ControlMaps.First(e => e.Address == 2);
        Assert.Equal(5, start.FunctionCode);
        Assert.Contains("PcsStartCommand", pointMap.ParamModelLookup[start.ParamName].Arg1);
        var stop = pointMap.ControlMaps.First(e => e.Address == 3);
        Assert.Contains("PcsStopCommand", pointMap.ParamModelLookup[stop.ParamName].Arg1);

        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simEmu1");
        Assert.Equal(ControlAction.Start, catalog.FindControl("yk2")!.Action);
        Assert.Equal(ControlAction.Stop, catalog.FindControl("yk3")!.Action);
    }

    [Fact]
    public void Yb_catalog_compiles_core_controls()
    {
        var pointMap = new ModbusPointMap(EmuCsvPath, "simEmu1");
        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simEmu1");

        Assert.Equal(6, catalog.ControlPoints.Count);
        Assert.Contains(catalog.ControlPoints, p => p.ParamName == "yk2");
        Assert.Contains(catalog.ControlPoints, p => p.ParamName == "yk3");
        Assert.Contains(catalog.ControlPoints, p => p.ParamName == "yt7");
        Assert.Contains(catalog.ControlPoints, p => p.ParamName == "yt8");
    }
}
