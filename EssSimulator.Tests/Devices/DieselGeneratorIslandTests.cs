using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Tests.Devices;

public class DieselGeneratorIslandTests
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
        IslandVoltageRampSec = 0.5,
        IslandBuildConfirmSec = 0.1,
        IslandLoadPickupDelaySec = 0,
        IslandLoadPickupIntervalSec = 0,
        GridRestoreConfirmSec = 0.5,
        AutoReconnectOnGridRestore = autoReconnect
    };

    private static DieselGeneratorDevice NewDevice(DieselGeneratorConfig? cfg = null)
    {
        var device = new DieselGeneratorDevice("dg1", cfg ?? IslandConfig());
        device.SetGridState(35000, 50, true);
        return device;
    }

    private static void StepSeconds(DieselGeneratorDevice dg, double seconds, double dt = 0.1)
    {
        int count = Math.Max(1, (int)Math.Ceiling(seconds / dt));
        for (int i = 0; i < count; i++)
            dg.Step(TimeSpan.FromSeconds(dt));
    }

    private static DieselGeneratorDevice BringToConnected(DieselGeneratorDevice dg)
    {
        Assert.True(dg.TryStart(out _));
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.True(dg.TrySetPower(300, 0, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        return dg;
    }

    private static DieselGeneratorDevice DriveToIslanded(DieselGeneratorDevice dg)
    {
        BringToConnected(dg);
        dg.SetGridState(35000, 50, false, 1.0, 50.0);
        for (int i = 0; i < 50 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            dg.Step(TimeSpan.FromSeconds(0.1));
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);
        return dg;
    }

    [Fact]
    public void NoAutoStart_WithoutManualStart_OpenMainRemainsStopped()
    {
        var dg = new DieselGeneratorDevice("dg1", IslandConfig());
        dg.SetGridState(0, 0, false, 1.0, 50.0);
        StepSeconds(dg, 2.0, 0.1);
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.False(dg.GetSnapshot().IslandGridForming);
    }

    [Fact]
    public void Connected_IsolatedLoss_IslandFormsThenSuppliesAndLimitsDemand()
    {
        var dg = BringToConnected(NewDevice());

        dg.SetGridState(35000, 50, false, 1.0, 50.0);
        dg.Step(TimeSpan.FromSeconds(0.05));
        var separating = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.IslandForming, separating.RunState);
        Assert.False(separating.BreakerClosed);
        Assert.Equal(0, separating.OutputActivePowerKw);
        Assert.True(separating.Alarms.HasFlag(DieselGeneratorAlarm.GridLost));

        StepSeconds(dg, 0.2, 0.05);
        Assert.Equal(DieselGeneratorRunState.IslandForming, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().IslandVoltageV > 1000);
        Assert.True(dg.TryGetIslandVoltageInjection(out _, out _));

        for (int i = 0; i < 20 && dg.GetSnapshot().RunState != DieselGeneratorRunState.Islanded; i++)
            dg.Step(TimeSpan.FromSeconds(0.05));
        var islanded = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, islanded.RunState);
        Assert.True(islanded.BreakerClosed);
        Assert.True(islanded.IslandGridForming);
        Assert.True(islanded.StartCompleted);
        Assert.InRange(islanded.IslandVoltageV, 34999, 35001);

        dg.SetIslandLoadDemand(600, 100);
        dg.Step(TimeSpan.FromSeconds(0.1));
        var loaded = dg.GetSnapshot();
        Assert.Equal(600, loaded.OutputActivePowerKw, 6);
        Assert.Equal(100, loaded.OutputReactivePowerKvar, 6);
        Assert.False(loaded.IslandOverload);
        Assert.Equal(0, loaded.IslandUnservedActivePowerKw);
        Assert.True(loaded.PowerFactor > 0.9);

        dg.SetIslandLoadDemand(1300, 0);
        dg.Step(TimeSpan.FromSeconds(0.1));
        var overloaded = dg.GetSnapshot();
        Assert.True(overloaded.IslandOverload);
        Assert.True(overloaded.Alarms.HasFlag(DieselGeneratorAlarm.Overload));
        Assert.Equal(1000, overloaded.IslandServedActivePowerKw, 6);
        Assert.Equal(300, overloaded.IslandUnservedActivePowerKw, 6);
        Assert.Equal(1000, overloaded.OutputActivePowerKw, 6);

        Assert.True(dg.TryStop(out _));
        var stopped = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Cooling, stopped.RunState);
        Assert.False(stopped.BreakerClosed);
        Assert.False(stopped.IslandGridForming);
        Assert.Equal(0, stopped.OutputActivePowerKw);
    }

    [Fact]
    public void Ready_WithMainOpen_WaitsForLossConfirmThenIslands()
    {
        var dg = NewDevice();
        Assert.True(dg.TryStart(out _));
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);

        dg.SetGridState(35000, 50, false, 1.0, 50.0);
        dg.Step(TimeSpan.FromSeconds(0.1));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.Equal(0.1, dg.GetSnapshot().IslandLossElapsedSec, 6);

        dg.Step(TimeSpan.FromSeconds(0.1));
        dg.Step(TimeSpan.FromSeconds(0.1));
        Assert.Equal(DieselGeneratorRunState.IslandForming, dg.GetSnapshot().RunState);
        StepSeconds(dg, 0.7, 0.1);
        Assert.Equal(DieselGeneratorRunState.Islanded, dg.GetSnapshot().RunState);
    }

    [Fact]
    public void Islanded_GridRestoreStableAndSynced_EnablesControlledReconnect()
    {
        var dg = DriveToIslanded(NewDevice());
        Assert.False(dg.GetSnapshot().ReconnectReady);
        Assert.False(dg.TryRequestGridReconnect(out _));

        dg.SetGridState(35000, 50, false, 1.0, 50.0);
        StepSeconds(dg, 0.4, 0.1);
        Assert.False(dg.GetSnapshot().ReconnectReady);
        Assert.False(dg.TryRequestGridReconnect(out _));

        StepSeconds(dg, 0.2, 0.1);
        var ready = dg.GetSnapshot();
        Assert.True(ready.ReconnectReady);
        Assert.True(dg.TryRequestGridReconnect(out _));
        Assert.True(dg.ConsumeGridReconnectRequest());
        Assert.False(dg.ConsumeGridReconnectRequest());

        dg.SetGridState(35000, 50, true, 1.0, 50.0);
        dg.Step(TimeSpan.FromSeconds(0.1));
        var connected = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Connected, connected.RunState);
        Assert.True(connected.BreakerClosed);
        Assert.False(connected.IslandGridForming);
        Assert.False(connected.ReconnectReady);
    }

    [Fact]
    public void Islanded_AutoReconnect_ProducesOneRequestOnlyWhenReady()
    {
        var dg = DriveToIslanded(NewDevice(IslandConfig(autoReconnect: true)));
        bool requested = false;
        for (int i = 0; i < 8 && !requested; i++)
        {
            dg.SetGridState(35000, 50, false, 1.0, 50.0);
            dg.Step(TimeSpan.FromSeconds(0.1));
            requested = dg.ConsumeGridReconnectRequest();
        }
        Assert.True(requested);
        Assert.False(dg.ConsumeGridReconnectRequest());
    }

    [Fact]
    public void Islanded_FaultProtectionTripsAndResetClearsMode()
    {
        var dg = DriveToIslanded(NewDevice());
        dg.SetIslandLoadDemand(500, 0);
        dg.Step(TimeSpan.FromSeconds(0.1));
        Assert.True(dg.TryInjectFault(DieselGeneratorAlarm.LowOilPressure, out _));
        var fault = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Fault, fault.RunState);
        Assert.False(fault.BreakerClosed);
        Assert.False(fault.IslandGridForming);
        Assert.Equal(0, fault.OutputActivePowerKw);

        Assert.True(dg.TryResetFault(out _));
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.False(dg.GetSnapshot().IslandGridForming);
    }

    [Fact]
    public void OtherGridFormingPresent_DieselDoesNotInjectSecondVfSource()
    {
        var dg = BringToConnected(NewDevice());
        dg.SetExternalGridFormingPresence(true);
        dg.SetGridState(35000, 50, false, 1.0, 50.0);
        dg.Step(TimeSpan.FromSeconds(0.2));
        var follower = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Islanded, follower.RunState);
        Assert.False(follower.IslandGridForming);
        Assert.False(dg.TryGetIslandVoltageInjection(out _, out _));
        Assert.True(follower.OtherGridFormingPresent);
    }
}
