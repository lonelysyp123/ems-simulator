using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class DieselStsProtectedNetworkIntegrationTests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);

    private static EnergyStorageSystem CreateEss()
    {
        var cfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() },
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "小容量孤岛柴发",
                RatedPowerKw = 100,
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
                        Name = "带本地储能的受保护网络 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
                        RatedCurrentA = 1000,
                        PreferredSource = StsSourceId.A,
                        AutoTransferEnabled = true,
                        AutoRetransferEnabled = false
                    },
                    OutputNetwork = new StsProtectedOutputNetworkConfig
                    {
                        BusId = "protected-bus",
                        Name = "受保护输出母线",
                        AutoBalanceStorageInGridMode = true,
                        Loads =
                        {
                            new StsOutputLoadConfig
                            {
                                Id = "load1", Name = "受保护负载", ActivePowerKw = 600, ReactivePowerKvar = 100
                            }
                        },
                        Storages =
                        {
                            new StsOutputStorageConfig
                            {
                                Id = "storage1",
                                Name = "本地平衡储能",
                                RatedPowerKw = 1000,
                                MaxPowerKw = 1000,
                                MaxChargePowerKw = 1000,
                                MaxDischargePowerKw = 1000,
                                RatedEnergyKwh = 1000,
                                InitialSoc = 0.6,
                                MinSoc = 0.1,
                                MaxSoc = 0.95,
                                Efficiency = 1.0,
                                MaxChargeRate = 2.0,
                                // 本用例只让它在并网模式分担负荷；离网建压能力关闭，避免掩盖柴发准入路径。
                                GridFormingEnabled = false
                            }
                        }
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
    public void DieselIslandAcceptance_UsesProtectedNetworkNetExchangeWithStorage_NotStaticLoad()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var branch = Assert.Single(ess.StsBranches);
        var time = T0;
        Assert.True(dg.TryStart(out _));
        for (int i = 0; i < 20 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.A; i++)
            time = Step(ess, time);
        Assert.Equal(StsRunState.OnA, branch.GetSnapshot().Device.RunState);
        var before = branch.GetSnapshot().ProtectedOutput!;
        Assert.Equal(600, before.StorageDischargePowerKw, 3);
        Assert.Equal(0, before.NetExchangeActivePowerKw, 3);

        // 电网失电：柴发只有 100 kW，但受保护负载 600 kW 已由输出侧储能分担，净需求为 0。
        // 旧逻辑用静态 600 kW 预测会错误拒绝 B；正确逻辑应允许 B 接载。
        ess.SetMainBreakerClosed(false);
        for (int i = 0; i < 80 && branch.GetSnapshot().Device.ActiveSource != StsSourceId.B; i++)
            time = Step(ess, time);
        time = Step(ess, time);
        var dgSnap = dg.GetSnapshot();
        var snap = branch.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, dgSnap.RunState);
        Assert.True(dgSnap.IslandGridForming);
        Assert.Equal(StsRunState.OnB, snap.Device.RunState);
        Assert.Equal("BConnected", snap.ProtectedOutput!.SupplyMode);
        Assert.Equal(600, snap.ProtectedOutput.StorageDischargePowerKw, 3);
        Assert.Equal(0, snap.ProtectedOutput.NetExchangeActivePowerKw, 3);
        Assert.InRange(snap.Allocation.SourceB.ActivePowerKw, -0.1, 0.1);
        Assert.InRange(dgSnap.IslandDemandActivePowerKw, -0.1, 0.1);
        Assert.False(dgSnap.IslandOverload);
    }
}
