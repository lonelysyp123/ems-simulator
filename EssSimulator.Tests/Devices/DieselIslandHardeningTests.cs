using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.Mappers;

namespace EssSimulator.Tests.Devices;

public class DieselIslandHardeningTests : SimulatorHostTestBase
{
    private static DieselGeneratorConfig IslandConfig() => new()
    {
        Name = "孤岛柴发",
        RatedPowerKw = 1000,
        RatedPowerFactor = 0.8,
        RampKwPerSec = 0,
        StartDelaySec = 0,
        WarmupSec = 0,
        StartTimeoutSec = 5,
        SyncConfirmSec = 0,
        SyncTimeoutSec = 5,
        UnloadSec = 0,
        CooldownSec = 0,
        EnableIslandMode = true,
        IslandLossConfirmSec = 0.2,
        IslandVoltageRampSec = 0.2,
        IslandBuildConfirmSec = 0,
        IslandLoadPickupDelaySec = 0,
        IslandLoadPickupIntervalSec = 0,
        GridRestoreConfirmSec = 0.6,
        AutoReconnectOnGridRestore = false
    };

    private static EnergyStorageSystem CreateEss()
    {
        var simCfg = new SimulatorConfig
        {
            DieselGenerator = IslandConfig()
        };
        var ess = new EnergyStorageSystem(
            simCfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig { ActivePowerPlan = -100 },
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.Register("ess", ess);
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

    private static DateTime BringToIslanded(EnergyStorageSystem ess, DateTime time)
    {
        var dg = ess.DieselGenerator!;
        Assert.True(dg.TryStart(out _));
        time = Step(ess, time, 1.0);
        time = Step(ess, time, 1.0);
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.True(dg.TrySetPower(300, 0, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        time = Step(ess, time, 1.0);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);

        ess.SetMainBreakerClosed(false);
        time = Step(ess, time);
        for (int i = 0; i < 30 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time);
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().IslandGridForming);
        return time;
    }

    [Fact]
    public void MainBreakerClose_BeforeReconnectReady_IsBlockedThroughFacadeAndCli()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        time = BringToIslanded(ess, time);

        var before = dg.GetSnapshot();
        Assert.False(ess.IsMainBreakerClosed);
        Assert.False(before.ReconnectReady);

        Assert.False(DeviceControlFacade.TrySetMainBreaker(true, out var message));
        Assert.Contains("禁止合主断", message);
        Assert.False(ess.IsMainBreakerClosed);

        var command = new BreakerCommand().Execute(["set", "true"]);
        Assert.False(command.Success);
        Assert.Contains("禁止合主断", command.Message);
        Assert.False(ess.IsMainBreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);

        // 主断分闸命令不受合闸联锁影响。
        Assert.True(DeviceControlFacade.TrySetMainBreaker(false, out _));
        Assert.False(ess.IsMainBreakerClosed);
    }

    [Fact]
    public void MainBreakerClose_AfterReconnectReady_IsAllowedAndReturnsToGridConnected()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        time = BringToIslanded(ess, time);

        for (int i = 0; i < 20 && !dg.GetSnapshot().ReconnectReady; i++)
            time = Step(ess, time);
        Assert.True(dg.GetSnapshot().ReconnectReady);

        Assert.True(DeviceControlFacade.TrySetMainBreaker(true, out var message));
        Assert.Contains("主断路器合闸", message);
        Assert.True(ess.IsMainBreakerClosed);

        time = Step(ess, time);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        Assert.False(dg.GetSnapshot().IslandGridForming);
    }
}
