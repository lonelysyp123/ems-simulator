using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Plant;
using EssSimulator.EssDeviceSimModel.Thermal;
using Xunit;
using ModelPcsDeviceConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Devices;

public class PcsBmsRequestSeparationTests
{
    private static PcsDevice CreatePcs(double max = 100, double efficiency = 1.0) =>
        PcsDeviceFactory.Create("pcs_sep", new ModelPcsDeviceConfig
        {
            AcNominalLineVoltageV = 690,
            FrequencyHz = 50,
            DcVoltageRangeMinV = 20,
            DcVoltageRangeMaxV = 1500,
            MaxCurrentA = 1000,
            RatedPowerKw = max,
            MaxPowerKw = max,
            Efficiency = efficiency,
            GridLossCoefficient = 0,
            RampSlope = 10000,
            RampIntervalMs = 100,
            RampDelayMs = 0,
            DvDtTripThresholdVPerSec = 1_000_000,
            InrushPeakMultiplier = 0
        });

    private static void MakeGridConnected(PcsDevice pcs)
    {
        pcs.UpdateGridState(690, 50, true);
        pcs.TransitionToMode(OperationMode.Normal);
    }

    private static void Step(PcsDevice pcs, int count = 2)
    {
        for (int i = 0; i < count; i++)
            pcs.Update(800, 0, DateTime.UtcNow.AddMilliseconds(i * 100), TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void RequestedSetpoint_IsPreservedWhenBmsLimitTemporarilyClamps()
    {
        var pcs = CreatePcs();
        MakeGridConnected(pcs);
        pcs.ApplyBmsPowerLimits(maxChargePowerKw: 12, maxDischargePowerKw: 34);
        pcs.SetPowerCommand(-500, 0);
        Step(pcs);

        Assert.Equal(-12, pcs.GetCurrentState().ActivePower, 3);
        Assert.Equal(-500, pcs.PendingActiveSetpoint, 3);
        Assert.Equal(-12, pcs.EffectiveActivePowerTargetKw, 3);

        // 限值解除后，不需要 EMS 重新下发，PCS 按请求值回到自己的最大功率。
        pcs.ApplyBmsPowerLimits(null, null);
        Step(pcs);
        Assert.Equal(-100, pcs.GetCurrentState().ActivePower, 3);
        Assert.Equal(-500, pcs.PendingActiveSetpoint, 3);
    }

    [Fact]
    public void NormalZeroLimit_DoesNotLatch_AndRecoversWithoutNewCommand()
    {
        var pcs = CreatePcs();
        MakeGridConnected(pcs);
        pcs.ApplyBmsPowerLimits(50, 50);
        pcs.SetPowerCommand(-40, 0);
        Step(pcs);
        Assert.Equal(-40, pcs.GetCurrentState().ActivePower, 3);

        pcs.ApplyBmsPowerLimits(0, 0);
        Step(pcs);
        Assert.Equal(0, pcs.GetCurrentState().ActivePower, 3);

        pcs.ApplyBmsPowerLimits(50, 50);
        Step(pcs);
        Assert.Equal(-40, pcs.GetCurrentState().ActivePower, 3);
        Assert.False(pcs.IsBmsFaultBlockLatched);
    }

    [Fact]
    public void FaultBlock_LatchesAndRequiresFreshCommandAfterRecovery()
    {
        var pcs = CreatePcs();
        MakeGridConnected(pcs);
        pcs.ApplyBmsPowerLimits(50, 50, faultBlocked: true);
        pcs.SetPowerCommand(-40, 0);
        // 模拟下一拍 BMS 仍处于故障封锁。
        pcs.ApplyBmsPowerLimits(50, 50, faultBlocked: true);
        Step(pcs);
        Assert.Equal(0, pcs.GetCurrentState().ActivePower, 3);
        Assert.True(pcs.IsBmsFaultBlockLatched);

        // BMS 恢复但期间没有新的有效指令：仍保持零输出。
        pcs.ApplyBmsPowerLimits(50, 50, faultBlocked: false);
        Step(pcs);
        Assert.Equal(0, pcs.GetCurrentState().ActivePower, 3);
        Assert.True(pcs.IsBmsFaultBlockLatched);

        pcs.SetPowerCommand(-40, 0);
        Step(pcs);
        Assert.Equal(-40, pcs.GetCurrentState().ActivePower, 3);
        Assert.False(pcs.IsBmsFaultBlockLatched);
    }

    [Fact]
    public void CouplingLink_ConvertsDcPowerLimitsToAcUsingEfficiency()
    {
        var pcs = CreatePcs(max: 500, efficiency: 0.98);
        MakeGridConnected(pcs);
        var rack = BmsRackFactory.CreateRack(new BmsDeviceConfig
        {
            ClusterCount = 1,
            PackCount = 2,
            CellSeriesCount = 10,
            CellParallelCount = 1,
            CellNominalVoltage = 3.2,
            CellNominalCapacity = 314,
            CellInitialSoc = 0.5
        });
        var bms = new BmsRackDevice("bms_dc", rack, new BmsLimitConfig
        {
            Mode = BmsLimitMode.PredictiveSop,
            PowerBasis = BmsPowerBasis.Dc,
            DefaultMaxRate = 0.5,
            MaxRecoveryKwPerSec = 0,
            MaxRecoveryAPerSec = 0
        });
        bms.SetPcsLinked(true);
        var thermal = new PlantThermalSystem(
            new ThermalRuntimeConfig { Enabled = false, Climate = new ClimateConfig { FixedCelsius = 25 } },
            bmsChannelCount: 1,
            initialTime: DateTime.UtcNow);
        var link = new PcsBmsDcCouplingLink(pcs, bms, 0);
        link.Step(thermal, DateTime.UtcNow, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

        var snapshot = bms.AppliedLimitSnapshot;
        Assert.NotNull(snapshot);
        Assert.Equal(BmsPowerBasis.Dc, snapshot!.PowerBasis);
        var dc = snapshot.Envelope;
        var ac = pcs.GetEffectiveActivePowerLimits();
        Assert.True(dc.MaxChargePowerKw > 0);
        Assert.True(dc.MaxDischargePowerKw > 0);
        Assert.Equal(dc.MaxChargePowerKw / 0.98, ac.MaxChargePowerKw, 2);
        Assert.Equal(dc.MaxDischargePowerKw * 0.98, ac.MaxDischargePowerKw, 2);
    }
}
