using EssSimulator.DataExchange.Catalog;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

/// <summary>高特电表 gt 点表：35 个输入寄存器点与核心映射。</summary>
public class GtMeterPointMapTests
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

    private static string EmCsvPath =>
        Path.Combine(FindRepoRoot(), "pointmaps", "models", "em", "gt", "em.csv");

    [Fact]
    public void Gt_is_discovered_as_em_model()
    {
        var types = DeviceModelRegistry.ListTypes(FindRepoRoot());
        var em = types.Single(t => t.Id == "em");
        Assert.Contains("gt", em.Models.Select(m => m.Id));
    }

    [Fact]
    public void Gt_has_35_input_register_points()
    {
        var pointMap = new ModbusPointMap(EmCsvPath, "simEm1");

        Assert.Equal(35, pointMap.RawMaps[0].Length);
        Assert.Equal(35, pointMap.DataMaps.Count);
        Assert.Empty(pointMap.ControlMaps);
        Assert.Equal(35, pointMap.DataMaps.Select(e => e.Address).Distinct().Count());

        var energy = pointMap.DataMaps[0];
        Assert.Equal(290, energy.Address);
        Assert.Equal("yc1", energy.ParamName);
        Assert.Equal("int32", energy.Type);
        Assert.Equal(32, energy.Size);
    }

    [Fact]
    public void Gt_binds_core_voltage_frequency_and_power_factor()
    {
        var pointMap = new ModbusPointMap(EmCsvPath, "simEm1");
        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simEm1");

        Assert.Equal(19, catalog.TelemetryPoints.Count);

        foreach (var (address, field, scale) in new[]
                 {
                     (290, "ForwardActiveEnergy", 5.0 / 3.0),
                     (301, "PhaseACurrent", 5.0 / 3.0),
                     (307, "PhaseAActivePower", 50.0 / 3.0),
                     (329, "TotalApparentPower", 50.0 / 3.0),
                     (298, "PhaseAVoltage", 10.0),
                     (299, "PhaseBVoltage", 10.0),
                     (300, "PhaseCVoltage", 10.0),
                     (304, "Frequency", 100.0),
                     (334, "PowerFactor", 1000.0),
                 })
        {
            var point = pointMap.DataMaps.Single(e => e.Address == address);
            Assert.Equal(scale, point.Scale, precision: 10);
            Assert.Contains($"em.{field}", pointMap.ParamModelLookup[point.ParamName].Arg1);
        }
    }
}
