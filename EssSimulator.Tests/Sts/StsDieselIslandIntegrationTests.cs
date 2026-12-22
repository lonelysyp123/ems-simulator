using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.Sts;

public class StsDieselIslandIntegrationTests
{
    private static EnergyStorageSystem CreateEss()
    {
        var cfg = new SimulatorConfig
        {
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "孤岛柴发",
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
            },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Station35Mains,
                    SourceBBusId = RuntimeBusIds.Station35,
                    ProtectedLoadActivePowerKw = 600,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "柴发受保护负载 STS",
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
    public void GridLoss_StsTransfersProtectedLoadToDieselIslandAfterBIslanded()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var branch = Assert.Single(ess.StsBranches);
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(dg.TryStart(out _));
        for (int i = 0; i < 8 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);
        Assert.Equal(StsRunState.OnA, branch.GetSnapshot().Device.RunState);
        Assert.Equal(600, branch.GetSnapshot().Allocation.SourceA.ActivePowerKw, 6);
        Assert.Equal(0, branch.GetSnapshot().Allocation.SourceB.ActivePowerKw);

        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.B; i++)
            time = Step(ess, time);
        time = Step(ess, time);

        var dgSnap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, dgSnap.RunState);
        Assert.True(dgSnap.IslandGridForming);
        Assert.Equal(StsRunState.OnB, branch.GetSnapshot().Device.RunState);
        Assert.Equal(StsSourceId.B, branch.GetSnapshot().Device.ActiveSource);
        Assert.Equal(600, branch.GetSnapshot().Allocation.SourceB.ActivePowerKw, 6);
        Assert.Equal(0, branch.GetSnapshot().Allocation.SourceA.ActivePowerKw);
        Assert.InRange(ess.StationBus35LineVoltageV, 34999, 35001);
        Assert.Equal(600, dgSnap.IslandDemandActivePowerKw, 6);
        Assert.Equal(600, dgSnap.OutputActivePowerKw, 6);
        Assert.False(dgSnap.IslandOverload);
    }

    [Fact]
    public void DieselIslandOverCapacity_DoesNotAcceptStsBLoad()
    {
        var lowCapacity = new DieselGeneratorConfig
        {
            Name = "小容量柴发",
            RatedPowerKw = 500,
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
            GridRestoreConfirmSec = 0.2
        };
        var config = new SimulatorConfig
        {
            DieselGenerator = lowCapacity,
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Station35Mains,
                    SourceBBusId = RuntimeBusIds.Station35,
                    ProtectedLoadActivePowerKw = 600,
                    ProtectedLoadReactivePowerKvar = 0,
                    Device = new StsDeviceConfig
                    {
                        Name = "超容量受保护负载",
                        VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
                        RatedCurrentA = 1000,
                        PreferredSource = StsSourceId.A
                    }
                }
            }
        };
        using var small = new EnergyStorageSystem(
            config, new PcsPhysicalConfig(), new TransformerConfig(), new UnitTransformerConfig(),
            new LoadConfig(), new PccConfig(), new MeterConfig());
        small.SetMainBreakerClosed(true);
        var smallDg = small.DieselGenerator!;
        var smallBranch = Assert.Single(small.StsBranches);
        var simTime = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(smallDg.TryStart(out _));
        for (int i = 0; i < 8 && smallBranch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            simTime = Step(small, simTime);
        small.SetMainBreakerClosed(false);
        for (int i = 0; i < 100 && smallDg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            simTime = Step(small, simTime);
        for (int i = 0; i < 20; i++)
            simTime = Step(small, simTime);
        Assert.Equal(DieselGeneratorRunState.Islanded, smallDg.GetSnapshot().RunState);
        Assert.NotEqual(StsRunState.OnB, smallBranch.GetSnapshot().Device.RunState);
        Assert.Equal(0, smallBranch.GetSnapshot().Allocation.SourceB.ActivePowerKw);
    }
}
