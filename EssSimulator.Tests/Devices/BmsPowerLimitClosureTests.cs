using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Plant;
using EssSimulator.EssDeviceSimModel.Thermal;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using ModelPcsDeviceConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Devices;

public class BmsPowerLimitClosureTests
{
    private static PcsDevice CreatePcs(string id, double rated = 100, double max = 100) =>
        PcsDeviceFactory.Create(id, new ModelPcsDeviceConfig
        {
            AcNominalLineVoltageV = 690,
            FrequencyHz = 50,
            DcVoltageRangeMinV = 20,
            DcVoltageRangeMaxV = 1000,
            MaxCurrentA = 500,
            RatedPowerKw = rated,
            MaxPowerKw = max,
            Efficiency = 1.0,
            GridLossCoefficient = 0.0,
            RampSlope = 10000,
            RampIntervalMs = 100,
            RampDelayMs = 0,
            DvDtTripThresholdVPerSec = 1_000_000,
            InrushPeakMultiplier = 0.0
        });

    private static BmsRackDevice CreateBms(double soc = 0.5, bool linked = true)
    {
        var rack = BmsRackFactory.CreateRack(new BmsDeviceConfig
        {
            ClusterCount = 1,
            PackCount = 2,
            CellSeriesCount = 10,
            CellParallelCount = 1,
            CellNominalVoltage = 3.2,
            CellNominalCapacity = 314,
            CellInitialSoc = soc
        });
        var bms = new BmsRackDevice("bms_test", rack);
        if (linked)
            bms.SetPcsLinked(true);
        return bms;
    }

    private static PlantThermalSystem Thermal() => new(
        new ThermalRuntimeConfig { Enabled = false, Climate = new ClimateConfig { FixedCelsius = 25 } },
        bmsChannelCount: 1,
        initialTime: new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc));

    private static void MakeGridConnected(PcsDevice pcs)
    {
        pcs.UpdateGridState(690, 50, true);
        pcs.TransitionToMode(OperationMode.Normal);
    }

    [Fact]
    public void BmsEnvelope_ZeroAtHighSocAndUnlinked_AndPositiveAtMidSoc()
    {
        var high = CreateBms(soc: 0.92);
        var highEnv = high.GetPowerLimitEnvelope();
        Assert.Equal(0, highEnv.MaxChargePowerKw, 4);
        Assert.True(highEnv.MaxDischargePowerKw > 0);

        var mid = CreateBms(soc: 0.50);
        var midEnv = mid.GetPowerLimitEnvelope();
        Assert.True(midEnv.MaxChargePowerKw > 0);
        Assert.True(midEnv.MaxDischargePowerKw > 0);
        // 预测型 SOP 的功率按预测工作电压计算，允许略高于按标称电压换算的标称功率。
        Assert.True(midEnv.MaxChargePowerKw <= 20.096 * 0.5 * 1.15 + 0.01);

        var unlinked = CreateBms(soc: 0.50, linked: false);
        Assert.Equal(BmsPowerLimitEnvelope.Zero, unlinked.GetPowerLimitEnvelope());

        var faulted = CreateBms(soc: 0.50);
        faulted.Rack.GetRackState()!.IsFault = 1;
        Assert.Equal(BmsPowerLimitEnvelope.Zero, faulted.GetPowerLimitEnvelope());
    }

    [Fact]
    public void Pcs_ClampsBothSetpointAndRampedOutput_ToBmsEnvelope()
    {
        var pcs = CreatePcs("pcs_limit");
        MakeGridConnected(pcs);
        pcs.ApplyBmsPowerLimits(maxChargePowerKw: 12, maxDischargePowerKw: 34);

        pcs.SetPowerCommand(-500, 20);
        for (int i = 0; i < 5; i++)
            pcs.Update(600, 0, DateTime.UtcNow.AddMilliseconds(i * 100), TimeSpan.FromMilliseconds(100));

        Assert.Equal(-12, pcs.GetCurrentState().ActivePower, 3);
        Assert.Equal(12, pcs.GetCurrentState().ChargePowerLimitKw, 3);
        Assert.Equal(34, pcs.GetCurrentState().DischargePowerLimitKw, 3);

        pcs.SetPowerCommand(500, 0);
        pcs.Update(600, 0, DateTime.UtcNow.AddMilliseconds(600), TimeSpan.FromMilliseconds(100));
        Assert.Equal(34, pcs.GetCurrentState().ActivePower, 3);

        // 取消 BMS 包络后回到 PCS 自身的 100 kW 限幅。
        pcs.ApplyBmsPowerLimits(null, null);
        pcs.SetPowerCommand(500, 0);
        pcs.Update(600, 0, DateTime.UtcNow.AddMilliseconds(700), TimeSpan.FromMilliseconds(100));
        Assert.Equal(100, pcs.GetCurrentState().ActivePower, 3);
    }

    [Fact]
    public void PcsDto_ReportsEffectiveLimitsInsteadOfFixedPcsMaximum()
    {
        var src = new PcsState { ChargePowerLimitKw = 23, DischargePowerLimitKw = 47 };
        var dst = new EssSimulator.EssSimModelApi.EnergyManagementSystem.PcsData
        {
            ChargePowerLimit = 1000,
            BatteryChargePowerLimit = 1000,
            DischargePowerLimit = 1000,
            BatteryDischargePowerLimit = 1000
        };
        PcsMapper.MapPcsState(src, dst, null!);
        Assert.Equal(23, dst.ChargePowerLimit, 3);
        Assert.Equal(23, dst.BatteryChargePowerLimit, 3);
        Assert.Equal(47, dst.DischargePowerLimit, 3);
        Assert.Equal(47, dst.BatteryDischargePowerLimit, 3);
    }

    [Fact]
    public void PcsBmsCoupling_BlocksChargeBeforeBmsRackFaultAndAllowsAfterSocRecovery()
    {
        var pcs = CreatePcs("pcs_coupling");
        MakeGridConnected(pcs);
        var bms = CreateBms(soc: 0.92);
        var link = new PcsBmsDcCouplingLink(pcs, bms, 0);
        var thermal = Thermal();

        link.Step(thermal, DateTime.UtcNow, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        Assert.Equal(0, bms.GetPowerLimitEnvelope().MaxChargePowerKw, 4);
        Assert.Equal(0, pcs.GetEffectiveActivePowerLimits().MaxChargePowerKw, 4);
        pcs.SetPowerCommand(-50, 0);
        link.Step(thermal, DateTime.UtcNow.AddMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        Assert.Equal(0, pcs.GetCurrentState().ActivePower, 4);
        Assert.Equal(0, bms.Rack.GetRackState()!.IsFault);

        Assert.True(bms.TrySetSoc(0.50, out var message), message);
        link.Step(thermal, DateTime.UtcNow.AddMilliseconds(200), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        var env = bms.GetPowerLimitEnvelope();
        Assert.True(env.MaxChargePowerKw > 0);
        pcs.SetPowerCommand(-500, 0);
        for (int i = 0; i < 4; i++)
        {
            link.Step(thermal, DateTime.UtcNow.AddMilliseconds(300 + i * 100),
                TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        }
        Assert.InRange(pcs.GetCurrentState().ActivePower,
            -env.MaxChargePowerKw - 0.01, -env.MaxChargePowerKw * 0.5);
        Assert.True(pcs.GetCurrentState().ChargePowerLimitKw >= 0);
    }

    [Fact]
    public void BmsCurrentSignContract_IsConsistentAcrossPhysicalDtosAndMapper()
    {
        var charging = new BatteryStack { Current = +120f };
        var discharging = new BatteryStack { Current = -120f };
        Assert.Equal(2, charging.ChargeDischargeStatus);
        Assert.Equal(1, discharging.ChargeDischargeStatus);
        Assert.Equal(2, BmsMapper.GetOperationStatus(120f));
        Assert.Equal(1, BmsMapper.GetOperationStatus(-120f));
        Assert.Equal(0, BmsMapper.GetOperationStatus(0f));
    }
}
