using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Battery;
using Xunit;

namespace EssSimulator.Tests.Battery;

/// <summary>
/// 电芯模型物理接入：OCV 曲线、容量/电压窗口、内阻热损耗，以及默认模型的向后兼容。
/// </summary>
public class CellModelPhysicsTests
{
    private static CellModelConfig CustomModel() => new()
    {
        Id = "test-cell",
        Name = "测试电芯",
        Chemistry = "LFP",
        NominalVoltage = 3.2,
        NominalCapacityAh = 100,
        MinVoltage = 2.5,
        MaxVoltage = 3.65,
        InternalResistanceOhm = 0.01,
        ReferenceCRate = 2,
        MassKg = 0.05,
        SpecificHeatJPerKgK = 900,
        ThermalCoolingWPerK = 0.5,
        HeatGenerationScale = 1,
        CoolingFactorRefCelsius = 25,
        CoolingFactorMinAtCelsius = 55,
        CoolingFactorMinFraction = 0.3,
        Ocv = new List<CellOcvPoint>
        {
            new() { SocPercent = 0, Voltage = 3.00 },
            new() { SocPercent = 50, Voltage = 3.10 },
            new() { SocPercent = 100, Voltage = 3.40 }
        }
    };

    [Fact]
    public void DefaultProfile_MatchesLegacyOcvModel()
    {
        foreach (double soc in new[] { 0.0, 0.25, 0.5, 0.8, 1.0 })
        {
            Assert.Equal(
                LiFePO4BatteryOCVModel.GetVoltageFromSOC(soc, 0, false),
                CellOcvProfile.Default.GetVoltageFromSOC(soc, 0, false),
                6);
            Assert.Equal(
                LiFePO4BatteryOCVModel.GetVoltageFromSOC(soc, 2, true),
                CellOcvProfile.Default.GetVoltageFromSOC(soc, 2, true),
                6);
        }
    }

    [Fact]
    public void CustomProfile_InterpolatesOcvAndRateOffsets()
    {
        var profile = new CellOcvProfile(CustomModel());

        Assert.Equal(3.05, profile.GetVoltageFromSOC(0.25, 0, false), 6);
        Assert.Equal(3.10, profile.GetVoltageFromSOC(0.50, 0, false), 6);

        // 默认模型的 2C 偏移在 80% 为 +0.35/-0.35 V。
        Assert.Equal(3.28 + 0.35, CellOcvProfile.Default.GetVoltageFromSOC(0.80, 2, true), 6);
        Assert.Equal(3.28 - 0.35, CellOcvProfile.Default.GetVoltageFromSOC(0.80, 2, false), 6);
    }

    [Fact]
    public void SocFromVoltage_RoundTrips()
    {
        var profile = new CellOcvProfile(CustomModel());
        Assert.Equal(0.5, profile.GetSOCFromVoltage(3.10, 0, false), 4);
        Assert.Equal(0.25, profile.GetSOCFromVoltage(3.05, 0, false), 4);
    }

    [Fact]
    public void Pack_UsesSelectedModelCapacityAndOcv()
    {
        var pack = new BatteryPackSimulator(new PackConfiguration
        {
            SeriesCount = 2,
            ParallelCount = 1,
            NominalVoltage = 3.2,
            NominalCapacity = 100,
            InitialSoc = 0.5,
            PackInternalResistance = 0.05,
            CellModel = CustomModel()
        });

        var state = pack.GetPackState();
        Assert.Equal(3.10, pack.GetCellState(0, 0).Voltage, 3);
        Assert.Equal(6.20, state.TotalVoltage, 2);
        Assert.Equal(100, state.TotalCapacity, 2);
    }

    [Fact]
    public void HeatGenerationScale_ControlsOhmicTemperatureRise()
    {
        Assert.InRange(SteadyTemp(heatGenerationScale: 1.0), 26.5, 27.5);
        // 热损耗系数 0：完全没有 I²R 发热，电芯温度保持节点温度。
        Assert.InRange(SteadyTemp(heatGenerationScale: 0.0), 24.9, 25.1);
    }

    private static double SteadyTemp(double heatGenerationScale)
    {
        var model = CustomModel();
        model.HeatGenerationScale = heatGenerationScale;
        var pack = new BatteryPackSimulator(new PackConfiguration
        {
            SeriesCount = 1,
            ParallelCount = 1,
            NominalVoltage = 3.2,
            NominalCapacity = 100,
            InitialSoc = 0.5,
            PackInternalResistance = 0.05,
            CellModel = model
        });

        for (int i = 0; i < 1200; i++)
            pack.Update(10, 25, DateTime.UtcNow, TimeSpan.FromSeconds(1));

        return pack.GetCellState(0, 0).Temperature;
    }

    [Fact]
    public void RackFactory_AppliesSelectedModel_AndKeepsLegacyFallback()
    {
        var cfg = new BmsDeviceConfig
        {
            ClusterCount = 1,
            PackCount = 1,
            CellSeriesCount = 1,
            CellParallelCount = 1,
            CellInitialSoc = 0.5,
            PackInternalResistance = 0.05,
            ClusterInternalResistance = 0.1,
            RackInternalResistance = 0.02
        };

        var defaultRack = BmsRackFactory.CreateRack(cfg);
        Assert.Equal(314, defaultRack.GetRackConfig().ClusterConfig!.PackConfig.NominalCapacity, 3);
        Assert.Equal(3.25, defaultRack._clusters[0]._packs[0].GetCellState(0, 0).Voltage, 3);

        var modelRack = BmsRackFactory.CreateRack(cfg, CustomModel());
        Assert.Equal(100, modelRack.GetRackConfig().ClusterConfig!.PackConfig.NominalCapacity, 3);
        Assert.Equal(3.10, modelRack._clusters[0]._packs[0].GetCellState(0, 0).Voltage, 3);
        Assert.NotNull(modelRack.GetRackConfig().ClusterConfig!.PackConfig.CellModel);
    }
}
