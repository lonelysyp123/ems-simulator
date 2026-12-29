using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using Xunit;

namespace EssSimulator.Tests.Bms;

public class BmsCurrentLimitDeratingTests
{
    public BmsCurrentLimitDeratingTests()
    {
        BmsCurrentLimitDerating.Active = new BmsCurrentLimitDeratingConfig();
    }

    [Theory]
    [InlineData(25f, 1.0f)]
    [InlineData(5f, 0.2f)]
    [InlineData(0f, 0.1f)]
    [InlineData(45f, 0.5f)]
    [InlineData(50f, 0.0f)]
    public void ChargeTemp_MatchesSuggestedCurve(float t, float expected)
    {
        Assert.Equal(expected, BmsCurrentLimitDerating.ChargeTempFactor(t, t), 3);
    }

    [Theory]
    [InlineData(3.40f, 1.0f)]
    [InlineData(3.475f, 0.5f)]
    [InlineData(3.55f, 0.0f)]
    [InlineData(3.60f, 0.0f)]
    public void ChargeVoltage_LinearApproach(float v, float expected)
    {
        Assert.Equal(expected, BmsCurrentLimitDerating.ChargeVoltageFactor(v), 3);
    }

    [Theory]
    [InlineData(3.10f, 1.0f)]
    [InlineData(2.95f, 0.5f)]
    [InlineData(2.80f, 0.0f)]
    [InlineData(2.70f, 0.0f)]
    public void DischargeVoltage_LinearApproach(float v, float expected)
    {
        Assert.Equal(expected, BmsCurrentLimitDerating.DischargeVoltageFactor(v), 3);
    }

    [Fact]
    public void ChargeLimit_TakesMinOfSocTempVoltageThermal()
    {
        // SOC 中档=1，温度 45°C=0.5，电压未逼近=1，热=0.8 → min=0.5
        float f = BmsCurrentLimitDerating.ChargeLimitFactor(
            soc: 0.5f, minCellTempC: 45f, maxCellTempC: 45f, maxCellVoltageV: 3.3f, thermalFactor: 0.8f);
        Assert.Equal(0.5f, f, 3);
    }

    [Fact]
    public void Stack_MaxChargeCurrent_SumsClusters_AndRespectsClusterVoltageDerate()
    {
        var stack = new BatteryStack();
        var c1 = new BatteryCluster
        {
            Measurements =
            {
                SOC = 0.5f,
                NominalEnergyKWh = 100,
                MaxCRate = 0.5f,
                TotalVoltage = 1300f,
                MaxCellTemp = 25f,
                MinCellTemp = 25f,
                MaxCellVoltage = 3.3f,
                MinCellVoltage = 3.2f,
            }
        };
        var c2 = new BatteryCluster
        {
            Measurements =
            {
                SOC = 0.5f,
                NominalEnergyKWh = 100,
                MaxCRate = 0.5f,
                TotalVoltage = 1300f,
                MaxCellTemp = 25f,
                MinCellTemp = 25f,
                MaxCellVoltage = 3.3f,
                MinCellVoltage = 3.2f,
            }
        };
        stack.Cluseter.Add(c1);
        stack.Cluseter.Add(c2);

        float one = c1.Measurements.MaxChargeCurrent!.Value;
        Assert.Equal(one * 2f, stack.MaxChargeCurrent!.Value, 2);

        c1.Measurements.MaxCellVoltage = 3.55f;
        c2.Measurements.MaxCellVoltage = 3.55f;
        Assert.Equal(0f, stack.MaxChargeCurrent!.Value, 2);
    }

    [Fact]
    public void Cluster_MaxDischargePower_DeratesOnLowCellVoltage()
    {
        var m = new ClusterBasicMeasurements
        {
            SOC = 0.5f,
            NominalEnergyKWh = 100,
            MaxCRate = 0.5f,
            TotalVoltage = 1300f,
            MaxCellTemp = 25f,
            MinCellTemp = 25f,
            MaxCellVoltage = 3.3f,
            MinCellVoltage = 3.2f,
        };
        float fullP = m.MaxDischargePower!.Value;

        m.MinCellVoltage = 2.80f;
        Assert.Equal(0f, m.MaxDischargePower!.Value, 2);
        Assert.True(fullP > 10);
    }

    [Fact]
    public void Cluster_UsesEquilibriumVoltageForLimitsAndCurrentInsteadOfLoadedTerminalVoltage()
    {
        // SOC=0.5 时 SOC/温度不降额，基准功率=100kWh*0.5=50 kW。
        // 端电压被充电电流抬到 3.55 V（旧口径会降为 0）；平衡开路电压 3.475 V 对应电压因子 0.5。
        var m = new ClusterBasicMeasurements
        {
            SOC = 0.5f,
            NominalEnergyKWh = 100,
            MaxCRate = 0.5f,
            TotalVoltage = 1000,
            TotalOpenCircuitVoltage = 1250,
            MaxCellVoltage = 3.55f,
            MaxCellOpenCircuitVoltage = 3.475f,
            MinCellVoltage = 2.80f,
            MinCellOpenCircuitVoltage = 2.95f,
            MaxCellTemp = 25f,
            MinCellTemp = 25f,
        };

        Assert.Equal(25f, m.MaxChargePower!.Value, 2);
        // 25 kW / 1250 V = 20 A（用端电压 1000 V 会得到 25 A）
        Assert.Equal(20f, m.MaxChargeCurrent!.Value, 2);
        Assert.Equal(25f, m.MaxDischargePower!.Value, 2);
        Assert.Equal(20f, m.MaxDischargeCurrent!.Value, 2);

        // 旧样本/手工 DTO 没有平衡电压字段时仍回退端电压，保持兼容。
        m.TotalOpenCircuitVoltage = null;
        m.MaxCellOpenCircuitVoltage = null;
        m.MinCellOpenCircuitVoltage = null;
        m.MaxCellVoltage = 3.475f;
        m.MinCellVoltage = 2.95f;
        Assert.Equal(25f, m.MaxChargePower!.Value, 2);
        Assert.Equal(25f, m.MaxChargeCurrent!.Value, 2);
        Assert.Equal(25f, m.MaxDischargePower!.Value, 2);
        Assert.Equal(25f, m.MaxDischargeCurrent!.Value, 2);
    }
}
