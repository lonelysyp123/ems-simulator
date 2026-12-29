using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Plant;
using EssSimulator.EssDeviceSimModel.Thermal;
using EssSimulator.EssSimModelApi;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using Xunit;
using ModelPcsDeviceConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Devices;

public class BmsChargeLimitStabilityTests
{
    private const double ClusterEnergyKwh = 5 * 52 * 314 * 3.2 / 1000.0; // 261.248 kWh

    private static PcsDevice CreatePcs() => PcsDeviceFactory.Create("pcs_stability", new ModelPcsDeviceConfig
    {
        AcNominalLineVoltageV = 380,
        FrequencyHz = 50,
        DcVoltageRangeMinV = 20,
        DcVoltageRangeMaxV = 1500,
        MaxCurrentA = 200,
        RatedPowerKw = 125,
        MaxPowerKw = 130.5,
        Efficiency = 0.98,
        GridLossCoefficient = 0,
        RampSlope = 1,
        RampIntervalMs = 100,
        RampDelayMs = 0,
        DvDtTripThresholdVPerSec = 1_000_000,
        InrushPeakMultiplier = 0
    });

    private static (BmsRackDevice Device, BatteryManagementSystemData Dto) CreateBms(double soc)
    {
        var rack = BmsRackFactory.CreateRack(new BmsDeviceConfig
        {
            ClusterCount = 1,
            PackCount = 5,
            CellSeriesCount = 52,
            CellParallelCount = 1,
            CellNominalVoltage = 3.2,
            CellNominalCapacity = 314,
            CellInitialSoc = soc,
            PackInternalResistance = 0.005,
            ClusterInternalResistance = 0.05,
            RackInternalResistance = 0.005
        });
        var device = new BmsRackDevice("bms_stability", rack);
        device.SetPcsLinked(true);

        var dto = BmsDataGenerator.GenerateSampleData(1, 1, 5, 52, soc);
        var cluster = dto.BatteryStacks[0].Cluseter[0];
        cluster.Measurements.NominalEnergyKWh = (float)ClusterEnergyKwh;
        cluster.Measurements.MaxCRate = 0.5f;
        dto.BatteryStacks[0].MaxCRate = 0.5f;
        return (device, dto);
    }

    private static PlantThermalSystem Thermal() => new(
        new ThermalRuntimeConfig { Enabled = false, Climate = new ClimateConfig { FixedCelsius = 25 } },
        bmsChannelCount: 1,
        initialTime: new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void ChargeLimits_StayStable_WhenChargeTargetIsReissuedPeriodicallyAtHighSoc()
    {
        // 复现现场：SOC≈82% 时外部 EMS 每 3 s 重发一次 -125 kW 充电目标。
        // 旧实现用带充电极化/内阻压升的端电压做降额：电流升→端压升→功率/电流限值降→电流被夹；
        // 电流降→端压回落→限值升，EMS 再发目标后再次冲高，形成约 3 s 周期的锯齿振荡。
        var pcs = CreatePcs();
        pcs.UpdateGridState(690, 50, true);
        pcs.TransitionToMode(OperationMode.Normal);
        var (bms, dto) = CreateBms(soc: 0.82);
        var link = new PcsBmsDcCouplingLink(pcs, bms, 0);
        var thermal = Thermal();
        var t = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        double previousP = double.NaN;
        double previousI = double.NaN;
        double minP = double.MaxValue, maxP = double.MinValue;
        double minI = double.MaxValue, maxI = double.MinValue;
        double maxSingleStepDropP = 0;
        double maxSingleStepDropI = 0;

        for (int i = 0; i < 300; i++)
        {
            if (i % 30 == 0)
                pcs.SetPowerCommand(-125, 0);

            link.Step(thermal, t, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
            t = t.AddMilliseconds(100);
            BmsMapper.SyncTelemetryAndProtection(bms, dto);

            var env = bms.GetPowerLimitEnvelope();
            var stack = dto.BatteryStacks[0];
            Assert.Equal((float)env.MaxChargePowerKw, stack.MaxChargePower!.Value, 0.5f);
            Assert.Equal((float)env.MaxChargeCurrentA, stack.MaxChargeCurrent!.Value, 0.5f);

            if (i >= 3)
            {
                minP = Math.Min(minP, env.MaxChargePowerKw);
                maxP = Math.Max(maxP, env.MaxChargePowerKw);
                minI = Math.Min(minI, env.MaxChargeCurrentA);
                maxI = Math.Max(maxI, env.MaxChargeCurrentA);
                maxSingleStepDropP = Math.Max(maxSingleStepDropP, previousP - env.MaxChargePowerKw);
                maxSingleStepDropI = Math.Max(maxSingleStepDropI, previousI - env.MaxChargeCurrentA);
            }
            previousP = env.MaxChargePowerKw;
            previousI = env.MaxChargeCurrentA;
        }

        // 稳定随 SOC 缓慢下降，不应因周期重发目标而出现大幅跳变。
        Assert.True(maxSingleStepDropP < 0.5,
            $"最大充电功率不应在单步内下跳，实际最大下跳 {maxSingleStepDropP:F2} kW");
        Assert.True(maxSingleStepDropI < 0.6,
            $"最大充电电流不应在单步内下跳，实际最大下跳 {maxSingleStepDropI:F2} A");
        Assert.InRange(maxP - minP, 0, 6);
        Assert.InRange(maxI - minI, 0, 7);
        Assert.True(maxP > 78, $"最大充电功率应保持稳定，实际区间 [{minP:F2},{maxP:F2}]");
        Assert.True(pcs.GetCurrentState().ActivePower < -78,
            $"PCS 应持续按稳定包络充电，实际 {pcs.GetCurrentState().ActivePower:F2} kW");

        // 报告的端电压仍是带载端电压（保留真实物理量），降额约束用候选电流预测端电压。
        var clusterState = bms.Rack.GetRackState()!.ClusterStates[0];
        var clusterDto = dto.BatteryStacks[0].Cluseter[0].Measurements;
        Assert.True(clusterDto.MaxCellVoltage > clusterDto.MaxCellOpenCircuitVoltage + 0.005f);
        Assert.InRange(clusterState.PackStates.Max(p => p.MaxCellOpenCircuitVoltage), 3.27, 3.34);
    }
}
