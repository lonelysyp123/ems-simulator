using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Tests.Devices;

public class DieselGeneratorRuntimeTests
{
    private static DieselGeneratorConfig FastConfig() => new()
    {
        Name = "并网柴发",
        RatedPowerKw = 1000,
        RatedPowerFactor = 0.8,
        RampKwPerSec = 200,
        StartDelaySec = 0,
        WarmupSec = 0,
        StartTimeoutSec = 5,
        SyncConfirmSec = 0,
        SyncTimeoutSec = 5,
        UnloadSec = 0,
        CooldownSec = 0
    };

    private static EnergyStorageSystem CreateEss(bool withDiesel)
    {
        var simCfg = new SimulatorConfig();
        if (withDiesel)
            simCfg.DieselGenerator = FastConfig();
        return new EnergyStorageSystem(
            simCfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
    }

    private static DateTime Step(EnergyStorageSystem ess, DateTime time = default, double seconds = 1.0)
    {
        var t = time.AddSeconds(seconds);
        ess.PlantEngine.Step(t, TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds));
        return t;
    }

    [Fact]
    public void NoDieselConfig_LeavesModelAbsent()
    {
        using var ess = CreateEss(withDiesel: false);

        Assert.Null(ess.DieselGenerator);
        Assert.DoesNotContain(ess.RadialGraph.Bus35.Contributors, c => c.ContributorId == "dg1");
    }

    [Fact]
    public void DieselConfig_RegistersOnBus35_AndInjectsWhenConnected()
    {
        using var ess = CreateEss(withDiesel: true);
        var dg = ess.DieselGenerator;
        Assert.NotNull(dg);
        Assert.Equal(RuntimeBusIds.Station35, dg!.BusId);
        Assert.Contains(ess.RadialGraph.Bus35.Contributors, c => c.ContributorId == "dg1");

        var time = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(dg.TryStart(out _));
        time = Step(ess); // 进入 Ready，同时让首个潮流周期刷新全站频率/电压采样
        time = Step(ess); // 用上一拍刷新的频率完成采样
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().GridAvailable);

        Assert.True(dg.TrySetPower(400, 100, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        time = Step(ess);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        Assert.Equal(0, dg.ActivePowerOutputKw);

        time = Step(ess);
        Assert.Equal(200, dg.ActivePowerOutputKw, 6);
        time = Step(ess);
        Assert.Equal(400, dg.ActivePowerOutputKw, 6);
        Assert.Equal(100, dg.ReactivePowerOutputKvar, 6);
        Assert.InRange(ess.RadialGraph.Bus35.TotalActivePowerKw, 390, 410);
    }

    [Fact]
    public void MainBreakerOpen_TripsDieselWithoutIslandExport()
    {
        using var ess = CreateEss(withDiesel: true);
        var dg = ess.DieselGenerator!;
        var time = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(dg.TryStart(out _));
        time = Step(ess);
        time = Step(ess);
        Assert.True(dg.TrySetPower(300, 0, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        time = Step(ess);
        time = Step(ess);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        Assert.True(dg.ActivePowerOutputKw > 0);

        ess.SetMainBreakerClosed(false);
        time = Step(ess);

        var snap = dg.GetSnapshot();
        Assert.False(snap.BreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Cooling, snap.RunState);
        Assert.Equal(0, dg.ActivePowerOutputKw);
        Assert.Equal(0, dg.ReactivePowerOutputKvar);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.GridLost));
        Assert.Equal(0, ess.RadialGraph.Bus35.TotalActivePowerKw, 6);
    }
}
