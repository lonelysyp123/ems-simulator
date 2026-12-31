using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Station;

namespace EssSimulator.Tests.Combination;

[Trait("Category", "Slow")]
public class PvStorageDieselAcceptanceTests
{
    private static SimulatorConfig CreatePvDieselConfig(double loadActiveKw = 1200, int pvStringCount = 12)
    {
        return new SimulatorConfig
        {
            PvUnits =
            {
                new PvUnitRuntimeConfig
                {
                    Name = "光伏单元-1",
                    InverterCount = 1,
                    StringCount = pvStringCount,
                    ModulesPerString = 30,
                    InverterRatedPowerKw = 320,
                    InverterMaxPowerKw = 352
                }
            },
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "组合测试柴发",
                RatedPowerKw = 1000,
                RatedPowerFactor = 0.8,
                RampKwPerSec = 0,
                StartDelaySec = 0,
                WarmupSec = 0,
                SyncConfirmSec = 0,
                UnloadSec = 0,
                CooldownSec = 0,
                EnableIslandMode = true,
                IslandLossConfirmSec = 0.2,
                IslandVoltageRampSec = 0.2,
                IslandBuildConfirmSec = 0,
                IslandLoadPickupDelaySec = 0,
                IslandLoadPickupIntervalSec = 0,
                GridRestoreConfirmSec = 0.2
            }
        };
    }

    private static DateTime Step(EnergyStorageSystem ess, DateTime time, double seconds = 0.2)
    {
        var t = time.AddSeconds(seconds);
        var elapsed = TimeSpan.FromSeconds(seconds);
        ess.PlantEngine.Step(t, elapsed, elapsed);
        return t;
    }

    [Fact]
    public void PvRemainsGridFollowingOnEnergizedStationBus_WhenDieselFormsIsland()
    {
        var cfg = CreatePvDieselConfig();
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig { ActivePowerPlan = -1200, ReactivePowerPlan = -300 },
            new PccConfig(),
            new MeterConfig());
        ess.SetMainBreakerClosed(true);
        var dg = ess.DieselGenerator!;
        var pv = Assert.Single(ess.PvUnits);
        // 固定 STC 附近平面辐照，避免把气象/日照角度接入当成组合验收变量。
        pv.SetPlaneIrradianceWm2(1000);
        var time = new DateTime(2026, 8, 17, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(dg.TryStart(out _));
        // 默认 10 kW/s 爬坡，给予足够并网运行时间让光伏达到受限前的可用出力。
        for (int i = 0; i < 150; i++)
            time = Step(ess, time);
        double gridConnectedPv = pv.ActivePowerKw;
        Assert.True(gridConnectedPv > 200, $"并网期 PV 应有功出力，实际 {gridConnectedPv:F1} kW");

        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time);
        for (int i = 0; i < 3; i++)
            time = Step(ess, time);

        var dgSnap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, dgSnap.RunState);
        Assert.True(dgSnap.IslandGridForming);
        Assert.True(ess.StationBus35LineVoltageV > 30000);
        Assert.True(pv.ActivePowerKw > 200, $"孤岛内 PV 应继续发电，实际 {pv.ActivePowerKw:F1} kW");
        Assert.True(pv.HvActivePowerKw > 0);
        Assert.Equal(Math.Max(0, 1200 - pv.HvActivePowerKw), dgSnap.IslandDemandActivePowerKw, 1);
        Assert.True(dgSnap.OutputActivePowerKw > 100,
            $"柴发应只承担净负荷，实际 {dgSnap.OutputActivePowerKw:F1} kW");
    }

    [Fact]
    public void GridConnected_PvStorageDiesel_OperateTogetherWithBmsLimitEnforced()
    {
        var cfg = CreatePvDieselConfig();
        cfg.Devices.Add(new EssUnitConfig
        {
            Pcs = new List<Configuration.PcsDeviceConfig> { new() }
        });
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig { ActivePowerPlan = -1200, ReactivePowerPlan = -300 },
            new PccConfig(),
            new MeterConfig());
        ess.SetMainBreakerClosed(true);
        var dg = ess.DieselGenerator!;
        var pv = Assert.Single(ess.PvUnits);
        var pcs = Assert.Single(ess._pcsList);
        pv.SetPlaneIrradianceWm2(1000);
        ess.SetUnitBreakerClosed(0, true);
        ess.SetBmsPcsLinked(0, true);
        Assert.True(ess._bmsRackDevices[0].TrySetSoc(0.6, out _));
        Assert.True(dg.TryStart(out _));
        var time = new DateTime(2026, 8, 17, 12, 0, 0, DateTimeKind.Utc);

        for (int i = 0; i < 150; i++)
        {
            // 第一个电气周期先让并网点/单元变状态建立，再从带电态启动 PCS。
            if (i == 1)
            {
                pcs.SyncExternalRunCommand(true);
                pcs.UpdateGridState(690, 50, true);
                pcs.TransitionToMode(OperationMode.Normal);
                pcs.TransitionToGMode(GridMode.GridConnected);
                pcs.SetPowerCommand(120, 30);
            }
            time = Step(ess, time);
        }
        Assert.True(dg.TryRequestBreakerClose(out var closeMessage), closeMessage);
        for (int i = 0; i < 4; i++)
            time = Step(ess, time);

        Assert.True(pv.ActivePowerKw > 200, $"PV 应发电，实际 {pv.ActivePowerKw:F1} kW");
        var pcsEnd = pcs.GetCurrentState();
        Assert.True(pcs.GetCurrentState().ActivePower > 100,
            $"储能应放电，实际 {pcs.GetCurrentState().ActivePower:F1} kW, mode={pcsEnd.Mode}, gmode={pcsEnd.GMode}, grid={pcs.IsGridElectricallyAvailable}, avail={pcs.GridAvailable}, blk={pcs.GetEffectiveActivePowerLimits()}");
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().OutputActivePowerKw >= 0);
    }

    [Fact]
    public void PvArrayParameterSet_ChangesGenerationWithoutChangingModelTypeOrTopology()
    {
        var start = new DateTime(2026, 8, 17, 12, 0, 0, DateTimeKind.Utc);
        double GenerateWithStrings(int stringCount)
        {
            using var ess = new EnergyStorageSystem(
                CreatePvDieselConfig(pvStringCount: stringCount),
                new PcsPhysicalConfig { AcVoltageNominal = 690 },
                new TransformerConfig(),
                new UnitTransformerConfig(),
                new LoadConfig { ActivePowerPlan = -600, ReactivePowerPlan = -100 },
                new PccConfig(),
                new MeterConfig());
            ess.SetMainBreakerClosed(true);
            var pv = Assert.Single(ess.PvUnits);
            pv.SetPlaneIrradianceWm2(1000);
            var time = start;
            for (int i = 0; i < 150; i++)
                time = Step(ess, time);
            return pv.ActivePowerKw;
        }

        double small = GenerateWithStrings(6);
        double large = GenerateWithStrings(12);

        Assert.True(small > 50, $"6 组串应有出力，实际 {small:F1} kW");
        Assert.InRange(large / small, 1.75, 2.25);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DieselIsland_PvStorageDiesel_StorageFollowsOnlyWhenStationStrategyAuthorizesIt(
        bool allowStorageIslandFollow)
    {
        var cfg = CreatePvDieselConfig();
        cfg.Devices.Add(new EssUnitConfig
        {
            Pcs = new List<Configuration.PcsDeviceConfig> { new() }
        });
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig { ActivePowerPlan = -1200, ReactivePowerPlan = -300 },
            new PccConfig(),
            new MeterConfig(),
            stationCoordinatorFactory: host =>
                new DieselStsStationCoordinator(host, allowStorageIslandFollow));
        ess.SetMainBreakerClosed(true);
        var dg = ess.DieselGenerator!;
        var pv = Assert.Single(ess.PvUnits);
        var pcs = Assert.Single(ess._pcsList);
        pv.SetPlaneIrradianceWm2(1000);
        ess.SetUnitBreakerClosed(0, true);
        ess.SetBmsPcsLinked(0, true);
        Assert.True(ess._bmsRackDevices[0].TrySetSoc(0.6, out _));
        Assert.True(dg.TryStart(out _));
        var time = new DateTime(2026, 8, 17, 12, 0, 0, DateTimeKind.Utc);

        for (int i = 0; i < 150; i++)
        {
            if (i == 1)
            {
                pcs.SyncExternalRunCommand(true);
                pcs.UpdateGridState(690, 50, true);
                pcs.TransitionToMode(OperationMode.Normal);
                pcs.TransitionToGMode(GridMode.GridConnected);
                pcs.SetPowerCommand(120, 30);
            }
            time = Step(ess, time);
        }
        Assert.True(dg.TryRequestBreakerClose(out var closeMessage), closeMessage);
        for (int i = 0; i < 4; i++)
            time = Step(ess, time);
        Assert.True(pcs.GetCurrentState().ActivePower > 100);

        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time);
        for (int i = 0; i < 4; i++)
            time = Step(ess, time);
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().IslandGridForming);

        // 柴发已成为站级构网源，储能以原 P/Q 设定重新投入本地孤岛跟网。
        pcs.SyncExternalRunCommand(false);
        pcs.SyncExternalRunCommand(true);
        pcs.TransitionToMode(OperationMode.Normal);
        pcs.SetPowerCommand(120, 30);
        for (int i = 0; i < 80; i++)
            time = Step(ess, time);

        var pcsState = pcs.GetCurrentState();
        var dgSnap = dg.GetSnapshot();
        Assert.True(pv.ActivePowerKw > 200);
        if (allowStorageIslandFollow)
        {
            Assert.Equal(OperationMode.Normal, pcsState.Mode);
            Assert.Equal(GridMode.Islanded, pcsState.GMode);
            Assert.True(pcsState.ActivePower > 100, $"孤岛储能应继续放电，实际 {pcsState.ActivePower:F1} kW");
            Assert.True(pcsState.AcVoltage > 600, $"储能应采样本地孤岛电压，实际 {pcsState.AcVoltage:F1} V");
            Assert.True(pcs.IsStationAuthorizedIslandFollower);
            double expectedDemand = Math.Max(0,
                1200 - pv.HvActivePowerKw - pcsState.ActivePower);
            Assert.Equal(expectedDemand, dgSnap.IslandDemandActivePowerKw, 1);
            Assert.True(dgSnap.OutputActivePowerKw < 1200 - pv.HvActivePowerKw - 100,
                $"柴发应承担扣除储能放电后的净负荷，实际 {dgSnap.OutputActivePowerKw:F1} kW");
        }
        else
        {
            Assert.False(pcs.IsStationAuthorizedIslandFollower);
            Assert.Equal(0, pcsState.ActivePower);
            double expectedDemand = Math.Max(0, 1200 - pv.HvActivePowerKw);
            Assert.Equal(expectedDemand, dgSnap.IslandDemandActivePowerKw, 1);
            Assert.True(dgSnap.OutputActivePowerKw > expectedDemand - 1,
                $"禁止储能跟网时柴发应承担 PV 之外的全部负荷，实际 {dgSnap.OutputActivePowerKw:F1} kW");
        }
    }
}
