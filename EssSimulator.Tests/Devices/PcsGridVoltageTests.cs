using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using EssSimulator.EssSimModelApi.EnergyManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using EssSimulator.Web.Topology;
using Xunit;
using PcsDeviceConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Devices;

/// <summary>
/// PCS 交流侧电压上下限：拓扑参数 → PcsDevice → GridOverVoltage/GridUnderVoltage 告警位。
/// </summary>
public class PcsGridVoltageTests
{
    private static PcsDevice CreatePcs(double acVoltageMin = 323, double acVoltageMax = 437) =>
        PcsDeviceFactory.Create("pcs_test", new PcsDeviceConfig
        {
            AcNominalLineVoltageV = 380,
            FrequencyHz = 50,
            DcVoltageRangeMinV = 728,
            DcVoltageRangeMaxV = 936,
            AcVoltageRangeMinV = acVoltageMin,
            AcVoltageRangeMaxV = acVoltageMax,
            MaxCurrentA = 210,
            RatedPowerKw = 125,
            MaxPowerKw = 130.5,
            Efficiency = 0.98,
            GridLossCoefficient = 0,
            RampSlope = 100,
            RampIntervalMs = 100,
            RampDelayMs = 0
        });

    private static PcsState RunAtGridVoltage(PcsDevice pcs, double acVoltage, bool gridAvailable = true)
    {
        pcs.UpdateGridState(acVoltage, 50, gridAvailable);
        pcs.Update(800, 0, DateTime.UtcNow, TimeSpan.FromMilliseconds(100));
        return pcs.GetCurrentState();
    }

    [Theory]
    [InlineData(380.0, false, false)]
    [InlineData(323.0, false, false)] // 正好等于下限：不报欠压
    [InlineData(300.0, true, false)]  // 低于 323：欠压
    [InlineData(437.0, false, false)] // 正好等于上限：不报过压
    [InlineData(450.0, false, true)]  // 高于 437：过压
    public void GridVoltageFlags_UseConfiguredLimits(double acVoltage, bool expectUnder, bool expectOver)
    {
        var pcs = CreatePcs();

        var state = RunAtGridVoltage(pcs, acVoltage);

        Assert.Equal(expectUnder, state.GridUnderVoltage);
        Assert.Equal(expectOver, state.GridOverVoltage);
    }

    [Fact]
    public void GridVoltageFlags_AreDisabledWhenLimitsAreZero()
    {
        var under = RunAtGridVoltage(CreatePcs(0, 0), 300);
        var over = RunAtGridVoltage(CreatePcs(0, 0), 500);

        Assert.False(under.GridUnderVoltage);
        Assert.False(under.GridOverVoltage);
        Assert.False(over.GridUnderVoltage);
        Assert.False(over.GridOverVoltage);
    }

    [Fact]
    public void GridVoltageFlags_AreClearedWhenGridUnavailable()
    {
        var pcs = CreatePcs();
        var underState = RunAtGridVoltage(pcs, 300, gridAvailable: true);
        Assert.True(underState.GridUnderVoltage);

        var offline = RunAtGridVoltage(pcs, 300, gridAvailable: false);

        Assert.False(offline.GridUnderVoltage);
        Assert.False(offline.GridOverVoltage);
    }

    [Fact]
    public void Mapper_PublishesGridVoltageFlagsIntoAlarmSummary1()
    {
        var data = new PcsData();
        PcsMapper.MapPcsState(new PcsState
        {
            GridOverVoltage = true,
            GridUnderVoltage = false
        }, data, bms: null!);

        Assert.True(data.GridOverVoltage);
        Assert.False(data.GridUnderVoltage);
        Assert.NotEqual(0, data.AlarmSummary1 & (1 << 3));
        Assert.Equal(0, data.AlarmSummary1 & (1 << 4));
    }

    [Fact]
    public void TopologyTemplate_ExposesAcVoltageLimits()
    {
        var template = TopologyTemplates.Get("pcs");
        Assert.NotNull(template);

        Assert.Contains(template!.Parameters, p => p.Key == "acVoltageMin");
        Assert.Contains(template.Parameters, p => p.Key == "acVoltageMax");
        // 默认关闭，避免影响既有 690V 工程。
        Assert.Equal(0d, Convert.ToDouble(template.DefaultParameters["acVoltageMin"]));
        Assert.Equal(0d, Convert.ToDouble(template.DefaultParameters["acVoltageMax"]));
    }

    [Fact]
    public void Factory_CopiesAcVoltageLimits()
    {
        var cfg = PcsDeviceFactory.CreateConfig(new PcsPhysicalConfig
        {
            AcVoltageNominal = 380,
            AcVoltageRangeMin = 323,
            AcVoltageRangeMax = 437
        }, new PcsRampConfig());

        Assert.Equal(323, cfg.AcVoltageRangeMinV, 3);
        Assert.Equal(437, cfg.AcVoltageRangeMaxV, 3);
    }
}
