using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.EnergyManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using Xunit;

namespace EssSimulator.Tests.Devices;

/// <summary>
/// 电表计量方向：反向等价于 CT 极性接反，读数取反但母线实际潮流不变。
/// </summary>
public class MeterDirectionTests
{
    private static AcInternalQuantities Sample(double activePowerKw, double reactivePowerKvar) =>
        AcQuantityConverter.FromLineVoltageAndPower(
            220_000, activePowerKw, reactivePowerKvar, ThreePhaseConnection.Star, 50);

    [Fact]
    public void ForwardDirection_KeepsExistingSignAndEnergyCounters()
    {
        var meter = new MeterSimulator("pcc_meter", new MeterInstanceConfig());
        meter.SampleFrom(Sample(880, -200), TimeSpan.FromHours(1));

        Assert.True(meter.Telemetry.Primary.LineCurrentA > 0);
        Assert.Equal(880, meter.Telemetry.Primary.ActivePowerKw, 3);
        Assert.Equal(-200, meter.Telemetry.Primary.ReactivePowerKvar, 3);
        Assert.Equal(880, meter.Telemetry.ForwardActiveEnergyKwh, 3);
        Assert.Equal(0, meter.Telemetry.ReverseActiveEnergyKwh);
        Assert.Equal(0, meter.Telemetry.ForwardReactiveEnergyKvarh);
        Assert.Equal(200, meter.Telemetry.ReverseReactiveEnergyKvarh, 3);
    }

    [Fact]
    public void ReverseDirection_NegatesCurrentPowersAndFlipsEnergyDirection()
    {
        var meter = new MeterSimulator("pcc_meter", new MeterInstanceConfig
        {
            Direction = MeterDirection.Reverse
        });

        meter.SampleFrom(Sample(880, -200), TimeSpan.FromHours(1));

        // 电流、P/Q、PF 全部取反；电压与视在功率仍为正。
        Assert.True(meter.Telemetry.Primary.LineCurrentA < 0);
        Assert.Equal(-880, meter.Telemetry.Primary.ActivePowerKw, 3);
        Assert.Equal(200, meter.Telemetry.Primary.ReactivePowerKvar, 3);
        Assert.True(meter.Telemetry.Primary.PowerFactor < 0);
        Assert.Equal(220_000, meter.Telemetry.Primary.LineVoltageV, 0);
        Assert.True(meter.Telemetry.Primary.ApparentPowerKva > 0);

        // 二次侧与上报端子同样按方向取反。
        Assert.True(meter.Telemetry.Secondary.LineCurrentA < 0);
        Assert.True(meter.Telemetry.ReportedTerminal.Ia < 0);
        Assert.True(meter.Telemetry.ReportedTerminal.Ib < 0);
        Assert.True(meter.Telemetry.ReportedTerminal.Ic < 0);

        // 电能按取反后的 P/Q 累计：原正向有功进入反向；原感性无功进入正向（容性）。
        Assert.Equal(0, meter.Telemetry.ForwardActiveEnergyKwh);
        Assert.Equal(880, meter.Telemetry.ReverseActiveEnergyKwh, 3);
        Assert.Equal(200, meter.Telemetry.ForwardReactiveEnergyKvarh, 3);
        Assert.Equal(0, meter.Telemetry.ReverseReactiveEnergyKvarh);
    }

    [Fact]
    public void FillMeterFromSample_ReverseDirection_NegatesCurrentAndTotals()
    {
        var meter = new ElectricityMeterData { Direction = MeterDirection.Reverse };

        PcsMapper.FillMeterFromSample(meter, Sample(120, 30), totalP: 120, totalQ: 30);

        Assert.True(meter.PhaseACurrent < 0);
        Assert.True(meter.PhaseBCurrent < 0);
        Assert.True(meter.PhaseCCurrent < 0);
        Assert.Equal(-120, meter.TotalActivePower, 3);
        Assert.Equal(-30, meter.TotalReactivePower, 3);
        Assert.True(meter.TotalApparentPower > 0);
        Assert.True(meter.PowerFactor < 0);
        // 电压、频率不随方向变化。
        Assert.True(meter.LineVoltageAB > 0);
        Assert.Equal(50, meter.Frequency, 3);
    }
}
