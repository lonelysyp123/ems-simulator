using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.Sts;

public class StsDieselIslandIntegrationTests
{
    private static EnergyStorageSystem CreateEss(bool withIslandLoads = false)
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
        if (withIslandLoads)
        {
            // 先让 STS B 路建立供电，再按延时投入可切岛负荷，检验后续过载的切除顺序。
            cfg.DieselGenerator.IslandLoadPickupDelaySec = 1.0;
            cfg.IslandLoads = new List<IslandLoadConfig>
            {
                new() { Id = "L1-critical", Name = "控制负荷", Priority = 1, ActivePowerKw = 200 },
                new() { Id = "L2-process", Name = "工艺负荷", Priority = 2, ActivePowerKw = 300 }
            };
        }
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

    [Fact]
    public void DieselIslandOverload_WhileStsOnB_ShedsStsThenRestoresOnA()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var branch = Assert.Single(ess.StsBranches);
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(dg.TryStart(out _));
        for (int i = 0; i < 8 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);
        Assert.Equal(StsSourceId.A, branch.GetSnapshot().Device.ActiveSource);

        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.B; i++)
            time = Step(ess, time);
        Assert.Equal(StsSourceId.B, branch.GetSnapshot().Device.ActiveSource);
        Assert.False(dg.GetSnapshot().IslandOverload);

        // 柴发 1000 kW；站用基础负荷升至 700 kW 后，与 STS B 路 600 kW 合计超过有功上限。
        ess.SetLoadCharacteristic("activePower", -700);
        time = Step(ess, time);

        var branchSnap = branch.GetSnapshot();
        Assert.Equal(StsRunState.Isolated, branchSnap.Device.RunState);
        Assert.Equal(StsSourceId.None, branchSnap.Device.ActiveSource);
        Assert.Equal(StsSourceId.A, branchSnap.Device.PendingSource);
        Assert.Equal(StsTransitionReason.AutomaticCapacityTransfer, branchSnap.Device.LastTransitionReason);
        Assert.Equal(0, branchSnap.Allocation.SourceB.ActivePowerKw);
        Assert.Equal(0, branchSnap.Allocation.SourceA.ActivePowerKw);
        Assert.Equal(600, branchSnap.Allocation.UnservedActivePowerKw, 6);

        var dgSnap = dg.GetSnapshot();
        Assert.True(dgSnap.IslandGridForming);
        Assert.Equal(DieselGeneratorRunState.Islanded, dgSnap.RunState);
        Assert.Equal(700, dgSnap.IslandDemandActivePowerKw, 6);
        Assert.Equal(700, dgSnap.OutputActivePowerKw, 6);
        Assert.False(dgSnap.IslandOverload);

        // A 源恢复后，STS 按容量保护原因自动回切 A，而不是把 B 负载重新接回柴油机。
        ess.SetMainBreakerClosed(true);
        for (int i = 0; i < 30 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);
        var restored = branch.GetSnapshot();
        Assert.Equal(StsSourceId.A, restored.Device.ActiveSource);
        Assert.Equal(StsRunState.OnA, restored.Device.RunState);
        Assert.Equal(StsTransitionReason.AutomaticCapacityTransfer, restored.Device.LastTransitionReason);
        Assert.Equal(600, restored.Allocation.SourceA.ActivePowerKw, 6);
    }

    [Fact]
    public void DieselIslandOverload_ShedsAdjustableIslandLoadBeforeStsB()
    {
        using var ess = CreateEss(withIslandLoads: true);
        var dg = ess.DieselGenerator!;
        var branch = Assert.Single(ess.StsBranches);
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(dg.TryStart(out _));
        for (int i = 0; i < 8 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);

        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.B; i++)
            time = Step(ess, time);
        Assert.Equal(StsSourceId.B, branch.GetSnapshot().Device.ActiveSource);
        // 留出后续节拍完成岛侧负荷按容量投入/切除。
        for (int i = 0; i < 12 && !ess.GetIslandLoadSnapshots().Any(l => l.IsConnected); i++)
            time = Step(ess, time);
        time = Step(ess, time);

        var branchSnap = branch.GetSnapshot();
        Assert.Equal(StsSourceId.B, branchSnap.Device.ActiveSource);
        Assert.Equal(600, branchSnap.Allocation.SourceB.ActivePowerKw, 6);

        var loads = ess.GetIslandLoadSnapshots().ToDictionary(l => l.Id);
        Assert.True(loads["L1-critical"].IsConnected);
        Assert.False(loads["L2-process"].IsConnected);
        var dgSnap = dg.GetSnapshot();
        Assert.Equal(800, dgSnap.IslandDemandActivePowerKw, 6);
        Assert.Equal(800, dgSnap.OutputActivePowerKw, 6);
        Assert.False(dgSnap.IslandOverload);
    }
}
