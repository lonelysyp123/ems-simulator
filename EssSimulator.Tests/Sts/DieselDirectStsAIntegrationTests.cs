using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class DieselDirectStsAIntegrationTests
{
    private static readonly DateTime T0 = new(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

    private static EnergyStorageSystem CreateEss(double dieselRatedKw = 800, double loadKw = 600)
    {
        var cfg = new SimulatorConfig
        {
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "STS A 路专用柴发",
                HostBusId = RuntimeBusIds.Station35Mains,
                RatedPowerKw = dieselRatedKw,
                RatedPowerFactor = 0.8,
                RampKwPerSec = 0,
                StartDelaySec = 0,
                WarmupSec = 0,
                SyncConfirmSec = 0,
                UnloadSec = 0,
                CooldownSec = 0,
                EnableIslandMode = true,
                IslandLossConfirmSec = 0.1,
                IslandVoltageRampSec = 0.1,
                IslandBuildConfirmSec = 0,
                IslandLoadPickupDelaySec = 0,
                IslandLoadPickupIntervalSec = 0.1,
                GridRestoreConfirmSec = 0.2
            },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Station35Mains,
                    SourceBBusId = RuntimeBusIds.Station35,
                    ProtectedLoadActivePowerKw = loadKw,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "A 路柴发供电 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
                        RatedCurrentA = 1000,
                        PreferredSource = StsSourceId.A,
                        AutoTransferEnabled = true,
                        AutoRetransferEnabled = false
                    }
                }
            }
        };
        var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        ess.SetMainBreakerClosed(true);
        return ess;
    }

    private static DateTime Step(EnergyStorageSystem ess, DateTime time, double seconds = 0.2)
    {
        var t = time.AddSeconds(seconds);
        var elapsed = TimeSpan.FromSeconds(seconds);
        ess.PlantEngine.Step(t, elapsed, elapsed);
        return t;
    }

    [Fact]
    public void DieselDirectToStsA_FormsDedicatedMainsZoneWhileStationGridStaysConnected()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var branch = Assert.Single(ess.StsBranches);
        Assert.Equal(RuntimeBusIds.Station35Mains, ess.RadialGraph.DieselGeneratorBus!.BusId);
        Assert.True(ess.RadialGraph.DieselOnDedicatedStsSourceBus);
        var time = T0;
        Assert.True(dg.TryStart(out _));
        for (int i = 0; i < 40 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);
        // STS 闭合后，下一次物理步由协调器把该支路的 A 路需求回写给柴发。
        time = Step(ess, time);

        var snap = branch.GetSnapshot();
        var dgSnap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, dgSnap.RunState);
        Assert.True(dgSnap.IslandGridForming);
        Assert.Equal(StsRunState.OnA, snap.Device.RunState);
        Assert.Equal(StsSourceId.A, snap.Device.ActiveSource);
        Assert.InRange(snap.Allocation.SourceA.ActivePowerKw, 599.9, 600.1);
        Assert.Equal(0, snap.Allocation.SourceB.ActivePowerKw);
        Assert.InRange(dgSnap.IslandDemandActivePowerKw, 599.9, 600.1);
        Assert.InRange(dgSnap.OutputActivePowerKw, 599.9, 600.1);
        // 柴发只给 Mains 分区，站用 BUS_35 仍由主断/电网建立，不再由柴发承担站用基础账本。
        Assert.InRange(ess.RadialGraph.Bus35Mains.LineVoltageV, 33250, 36750);
        Assert.InRange(ess.RadialGraph.Bus35.LineVoltageV, 33250, 36750);

        // 主断断开后站用侧可失电，但直连 A 路的柴发分区继续独立供电。
        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 8; i++)
            time = Step(ess, time);
        Assert.Equal(StsSourceId.A, branch.GetSnapshot().Device.ActiveSource);
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);
        Assert.InRange(ess.RadialGraph.Bus35Mains.LineVoltageV, 33250, 36750);
        Assert.True(ess.RadialGraph.Bus35.LineVoltageV < 1.0);
    }

    [Fact]
    public void DieselDirectToStsA_OverCapacityDoesNotAcceptLoad()
    {
        using var small = CreateEss(dieselRatedKw: 100, loadKw: 600);
        var branch = Assert.Single(small.StsBranches);
        Assert.True(small.DieselGenerator!.TryStart(out _));
        var time = T0;
        for (int i = 0; i < 40; i++)
            time = Step(small, time);

        Assert.Equal(DieselGeneratorRunState.Islanded, small.DieselGenerator.GetSnapshot().RunState);
        Assert.NotEqual(StsSourceId.A, branch.GetSnapshot().Device.ActiveSource);
        Assert.Equal(0, branch.GetSnapshot().Allocation.SourceA.ActivePowerKw);
    }
}
