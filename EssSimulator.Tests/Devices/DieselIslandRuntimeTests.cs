using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Tests.Devices;

public class DieselIslandRuntimeTests
{
    private static DieselGeneratorConfig IslandConfig(bool autoReconnect = false) => new()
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
        IslandVoltageRampSec = 0.4,
        IslandBuildConfirmSec = 0.1,
        IslandLoadPickupDelaySec = 0,
        IslandLoadPickupIntervalSec = 0,
        GridRestoreConfirmSec = 0.3,
        AutoReconnectOnGridRestore = autoReconnect
    };

    private static EnergyStorageSystem CreateEss(bool autoReconnect = false)
    {
        var simCfg = new SimulatorConfig
        {
            DieselGenerator = IslandConfig(autoReconnect),
            IslandLoads = new List<IslandLoadConfig>
            {
                new() { Id = "L1-critical", Name = "控制负荷", Priority = 1, ActivePowerKw = 300 },
                new() { Id = "L2-process", Name = "工艺负荷", Priority = 2, ActivePowerKw = 300 },
                new() { Id = "L3-optional", Name = "非关键负荷", Priority = 3, ActivePowerKw = 500 }
            }
        };
        var ess = new EnergyStorageSystem(
            simCfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig { ActivePowerPlan = -100 },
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

    private static DateTime BringToConnected(EnergyStorageSystem ess, DateTime time)
    {
        var dg = ess.DieselGenerator!;
        Assert.True(dg.TryStart(out _));
        time = Step(ess, time, 1.0);
        time = Step(ess, time, 1.0);
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().GridAvailable);

        Assert.True(dg.TrySetPower(300, 0, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        time = Step(ess, time, 1.0);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        return time;
    }

    [Fact]
    public void MainBreakerOpen_EnabledIsland_UsesVfSourceAndShedsLowestPriority()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        time = BringToConnected(ess, time);

        ess.SetMainBreakerClosed(false);
        time = Step(ess, time, 0.2);
        for (int i = 0; i < 20 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time, 0.2);
        // 状态建立后下一拍让负荷控制器完成投切和出力回写。
        time = Step(ess, time, 0.2);

        var snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, snap.RunState);
        Assert.True(snap.IslandGridForming);
        Assert.True(snap.BreakerClosed);
        Assert.InRange(ess.StationBus35LineVoltageV, 34999, 35001);
        Assert.InRange(ess.RadialGraph.Bus35.LineVoltageV, 34999, 35001);
        Assert.Equal(700, snap.IslandDemandActivePowerKw, 6);
        Assert.Equal(700, snap.OutputActivePowerKw, 6);
        Assert.False(snap.IslandOverload);

        var loads = ess.GetIslandLoadSnapshots().ToDictionary(l => l.Id);
        Assert.True(loads["L1-critical"].IsConnected);
        Assert.True(loads["L2-process"].IsConnected);
        Assert.False(loads["L3-optional"].IsConnected);
        Assert.Equal(2, loads.Values.Count(l => l.IsSupplied));
    }

    [Fact]
    public void MainBreakerClose_GridFollowerRestoresAllLoadsAndPqMode()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        time = BringToConnected(ess, time);
        ess.SetMainBreakerClosed(false);
        time = Step(ess, time, 0.2);
        for (int i = 0; i < 20 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time, 0.2);
        time = Step(ess, time, 0.2);
        Assert.Equal(700, dg.GetSnapshot().OutputActivePowerKw, 6);

        ess.SetMainBreakerClosed(true);
        time = Step(ess, time, 0.2);
        var connected = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Connected, connected.RunState);
        Assert.False(connected.IslandGridForming);
        Assert.True(connected.BreakerClosed);
        Assert.All(ess.GetIslandLoadSnapshots(), l => Assert.True(l.IsConnected));
        Assert.All(ess.GetIslandLoadSnapshots(), l => Assert.False(l.IsSupplied));
        Assert.True(ess.IsMainBreakerClosed);

        time = Step(ess, time, 0.2);
        Assert.Equal(300, dg.GetSnapshot().OutputActivePowerKw, 6);
    }

    [Fact]
    public void GridRestore_AutoReconnectOption_RequestsMainCloseOnlyAfterConfirm()
    {
        using var ess = CreateEss(autoReconnect: true);
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        time = BringToConnected(ess, time);
        ess.SetMainBreakerClosed(false);
        time = Step(ess, time, 0.2);
        for (int i = 0; i < 20 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            time = Step(ess, time, 0.2);

        // 刚进入孤岛时恢复确认尚未完成，主断保持分闸。
        Assert.False(ess.IsMainBreakerClosed);
        for (int i = 0; i < 30 && !ess.IsMainBreakerClosed; i++)
            time = Step(ess, time, 0.2);
        Assert.True(ess.IsMainBreakerClosed);
        Assert.True(dg.GetSnapshot().ReconnectReady || dg.GetSnapshot().RunState == DieselGeneratorRunState.Connected);
    }
}
