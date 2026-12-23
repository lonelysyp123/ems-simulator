using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Devices;
using ModelPcsDeviceConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Devices;

public class PcsPowerCapabilityLimitsTests
{
    private static PcsDevice CreatePcs(string id, double rated, double max, double maxCurrentA)
    {
        return PcsDeviceFactory.Create(id, new ModelPcsDeviceConfig
        {
            AcNominalLineVoltageV = 690,
            FrequencyHz = 50,
            DcVoltageRangeMinV = 20,
            DcVoltageRangeMaxV = 1000,
            MaxCurrentA = maxCurrentA,
            RatedPowerKw = rated,
            MaxPowerKw = max,
            Efficiency = 1.0,
            GridLossCoefficient = 0.0,
            RampSlope = 100000,
            RampIntervalMs = 100,
            RampDelayMs = 0,
            DvDtTripThresholdVPerSec = 1_000_000,
            InrushPeakMultiplier = 0.0
        });
    }

    private static void StartGridConnected(PcsDevice pcs)
    {
        pcs.UpdateGridState(690, 50, true);
        pcs.TransitionToMode(OperationMode.Normal);
    }

    [Fact]
    public void NormalPq_ClampsCombinedApparentPowerInsteadOfRelyingOnOvercurrentTrip()
    {
        var pcs = CreatePcs("pcs_s_limit", rated: 100, max: 100, maxCurrentA: 500);
        StartGridConnected(pcs);

        pcs.SetPowerCommand(90, 90);
        pcs.Update(600, 0, DateTime.UtcNow, TimeSpan.FromSeconds(1));
        var state = pcs.GetCurrentState();
        double expectedS = 100 * 1.1;
        double actualS = Math.Sqrt(state.ActivePower * state.ActivePower
            + state.ReactivePower * state.ReactivePower);

        Assert.Equal(expectedS, actualS, 3);
        Assert.Equal(expectedS / Math.Sqrt(2), state.ActivePower, 3);
        Assert.Equal(expectedS / Math.Sqrt(2), state.ReactivePower, 3);
        Assert.True(state.ActivePower > 0 && state.ReactivePower > 0);
        Assert.Equal(0, state.FaultType);
    }

    [Fact]
    public void NormalPq_CurrentConstraintLimitsApparentPower_AtRatedAcVoltage()
    {
        const double maxCurrentA = 100;
        var pcs = CreatePcs("pcs_i_limit", rated: 200, max: 200, maxCurrentA: maxCurrentA);
        StartGridConnected(pcs);

        pcs.SetPowerCommand(100, 100);
        pcs.Update(600, 0, DateTime.UtcNow, TimeSpan.FromSeconds(1));
        var state = pcs.GetCurrentState();
        double expectedS = maxCurrentA * Math.Sqrt(3) * 690 / 1000.0;
        double actualS = Math.Sqrt(state.ActivePower * state.ActivePower
            + state.ReactivePower * state.ReactivePower);

        Assert.Equal(expectedS, actualS, 3);
        Assert.True(Math.Abs(state.AcCurrent) <= maxCurrentA + 0.01);
        Assert.Equal(0, state.FaultType);
    }

    [Fact]
    public void BmsEnvelope_IsAppliedBeforeApparentPowerScaling()
    {
        var pcs = CreatePcs("pcs_both_limit", rated: 100, max: 100, maxCurrentA: 500);
        StartGridConnected(pcs);
        pcs.ApplyBmsPowerLimits(maxChargePowerKw: 12, maxDischargePowerKw: 34);
        pcs.SetPowerCommand(500, 90);
        pcs.Update(600, 0, DateTime.UtcNow, TimeSpan.FromSeconds(1));

        var state = pcs.GetCurrentState();
        Assert.True(state.ActivePower <= 34 + 0.001);
        double actualS = Math.Sqrt(state.ActivePower * state.ActivePower
            + state.ReactivePower * state.ReactivePower);
        Assert.True(actualS <= 110 + 0.001);
        Assert.True(state.ReactivePower > 0);
    }
}
