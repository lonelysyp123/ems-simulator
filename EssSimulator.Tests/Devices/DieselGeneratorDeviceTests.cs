using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Tests.Devices;

public class DieselGeneratorDeviceTests
{
    private static DieselGeneratorConfig FastConfig() => new()
    {
        Name = "测试柴发",
        RatedPowerKw = 1000,
        RatedPowerFactor = 0.8,
        AcNominalLineVoltageV = 35000,
        FrequencyNominalHz = 50,
        StartDelaySec = 2,
        WarmupSec = 3,
        StartTimeoutSec = 10,
        SyncConfirmSec = 1,
        SyncTimeoutSec = 5,
        RampKwPerSec = 200,
        UnloadSec = 10,
        CooldownSec = 4
    };

    private static DieselGeneratorDevice NewDevice(DieselGeneratorConfig? cfg = null) =>
        new("dg1", cfg ?? FastConfig());

    private static void StepSeconds(DieselGeneratorDevice dg, double seconds, double dt = 1)
    {
        int count = (int)Math.Ceiling(seconds / dt);
        for (int i = 0; i < count; i++)
            dg.Step(TimeSpan.FromSeconds(dt));
    }

    private static DieselGeneratorDevice BringToReady(DieselGeneratorDevice dg)
    {
        dg.SetGridState(35000, 50, mainBreakerClosed: true);
        Assert.True(dg.TryStart(out _));
        StepSeconds(dg, 5);
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        return dg;
    }

    private static DieselGeneratorDevice BringToConnected(DieselGeneratorDevice dg, double p = 500, double q = 100)
    {
        BringToReady(dg);
        Assert.True(dg.TrySetPower(p, q, out _));
        Assert.True(dg.TryRequestBreakerClose(out _));
        StepSeconds(dg, 1);
        Assert.Equal(DieselGeneratorRunState.Connected, dg.GetSnapshot().RunState);
        return dg;
    }

    [Fact]
    public void Constructor_DerivesApparentPower_AndCapabilityLimits()
    {
        var dg = NewDevice();
        var snap = dg.GetSnapshot();

        Assert.Equal(1250, snap.RatedApparentPowerKva, 6);
        Assert.Equal(1000, snap.ActivePowerLimitKw, 6);
        Assert.Equal(DieselGeneratorRunState.Stopped, snap.RunState);

        Assert.True(dg.TrySetPower(1500, 1000, out _));
        snap = dg.GetSnapshot();
        Assert.Equal(1000, snap.ActivePowerCommandKw, 6);
        Assert.Equal(750, snap.ReactivePowerCommandKvar, 6);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.Overload));
    }

    [Fact]
    public void Start_NeedsCrankAndWarmup_ThenReady()
    {
        var dg = NewDevice();
        dg.SetGridState(35000, 50, true);

        Assert.True(dg.TryStart(out _));
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(DieselGeneratorRunState.Starting, dg.GetSnapshot().RunState);
        Assert.False(dg.GetSnapshot().EngineRunning);

        dg.Step(TimeSpan.FromSeconds(1));
        var crankDone = dg.GetSnapshot();
        Assert.True(crankDone.EngineRunning);
        Assert.Equal(DieselGeneratorRunState.Starting, crankDone.RunState);

        StepSeconds(dg, 3);
        var ready = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Ready, ready.RunState);
        Assert.True(ready.EngineRunning);
        Assert.False(ready.BreakerClosed);
        Assert.Equal(0, ready.OutputActivePowerKw);
    }

    [Fact]
    public void Start_WhenStartDelayExceedsTimeout_LatchesFault_AndResetClears()
    {
        var cfg = FastConfig();
        cfg.StartDelaySec = 10;
        cfg.StartTimeoutSec = 2;
        var dg = NewDevice(cfg);

        Assert.True(dg.TryStart(out _));
        dg.Step(TimeSpan.FromSeconds(2));
        var snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Fault, snap.RunState);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.StartTimeout));
        Assert.False(dg.TryStart(out _));

        Assert.True(dg.TryResetFault(out _));
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.Equal(DieselGeneratorAlarm.None, dg.GetSnapshot().Alarms);
    }

    [Fact]
    public void Close_RequiresReadyGridAndQualifiedDuration()
    {
        var dg = NewDevice();
        Assert.False(dg.TryRequestBreakerClose(out _));
        dg.SetGridState(35000, 50, true);
        Assert.True(dg.TryStart(out _));

        StepSeconds(dg, 5);
        Assert.True(dg.TryRequestBreakerClose(out _));
        dg.Step(TimeSpan.FromSeconds(0.5));
        Assert.False(dg.GetSnapshot().BreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);

        dg.Step(TimeSpan.FromSeconds(0.5));
        var snap = dg.GetSnapshot();
        Assert.True(snap.BreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Connected, snap.RunState);
        Assert.Equal(0, snap.OutputActivePowerKw);
    }

    [Fact]
    public void Close_RejectedWhenMainBreakerOpenOrBusDead()
    {
        var dg = NewDevice();
        dg.SetGridState(35000, 50, true);
        dg.TryStart(out _);
        StepSeconds(dg, 5);

        dg.SetGridState(35000, 50, mainBreakerClosed: false);
        Assert.False(dg.TryRequestBreakerClose(out var msg));
        Assert.Contains("禁止", msg);
        dg.Step(TimeSpan.FromSeconds(5));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.False(dg.GetSnapshot().BreakerClosed);

        dg.SetGridState(0, 0, mainBreakerClosed: true);
        Assert.False(dg.TryRequestBreakerClose(out _));
    }

    [Fact]
    public void SyncConditionsOutsideTolerance_TimeOutWithoutClosing()
    {
        var cfg = FastConfig();
        cfg.SyncTimeoutSec = 3;
        var dg = NewDevice(cfg);
        dg.SetGridState(39000, 50, true);
        dg.TryStart(out _);
        StepSeconds(dg, 5);

        Assert.True(dg.TryRequestBreakerClose(out _));
        StepSeconds(dg, 3);
        var snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Ready, snap.RunState);
        Assert.False(snap.BreakerClosed);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.SyncTimeout));
        Assert.Equal(0, snap.SyncQualifiedSec);
    }

    [Fact]
    public void GridLoss_WhileConnected_OpensBreakerImmediately_NoIslandOutput()
    {
        var dg = BringToConnected(dg: NewDevice(), p: 600, q: 100);
        StepSeconds(dg, 3);
        Assert.True(dg.GetSnapshot().OutputActivePowerKw > 500);

        // 即使 35 kV 上仍有电压（例如构网 PCS 支撑），主断分闸后柴发也必须退出。
        dg.SetGridState(35000, 50, mainBreakerClosed: false);
        dg.Step(TimeSpan.FromSeconds(1));
        var snap = dg.GetSnapshot();
        Assert.False(snap.BreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Cooling, snap.RunState);
        Assert.Equal(0, snap.OutputActivePowerKw);
        Assert.Equal(0, snap.OutputReactivePowerKvar);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.GridLost));
        Assert.True(snap.EngineRunning);

        StepSeconds(dg, 4);
        snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Stopped, snap.RunState);
        Assert.False(snap.EngineRunning);
        Assert.Equal(0, snap.OutputActivePowerKw);
    }

    [Fact]
    public void ConnectedOutput_RampsToSetpoint_AndStaysInsideApparentPowerCircle()
    {
        var dg = BringToConnected(NewDevice(), p: 800, q: 400);

        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(200, dg.GetSnapshot().OutputActivePowerKw, 6);
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.Equal(400, dg.GetSnapshot().OutputActivePowerKw, 6);
        StepSeconds(dg, 4);

        var snap = dg.GetSnapshot();
        Assert.Equal(800, snap.OutputActivePowerKw, 6);
        Assert.Equal(400, snap.OutputReactivePowerKvar, 6);
        double s = Math.Sqrt(snap.OutputActivePowerKw * snap.OutputActivePowerKw
            + snap.OutputReactivePowerKvar * snap.OutputReactivePowerKvar);
        Assert.True(s <= snap.RatedApparentPowerKva + 1e-6);
    }

    [Fact]
    public void NegativeOrOverLimitCommands_ReportAlarms_WithoutReverseExport()
    {
        var dg = NewDevice();
        Assert.True(dg.TrySetPower(-100, 1300, out _));
        var snap = dg.GetSnapshot();
        Assert.Equal(0, snap.ActivePowerCommandKw);
        Assert.Equal(1250, snap.ReactivePowerCommandKvar, 6);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.ReversePower));
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.Overload));

        Assert.True(dg.TrySetPower(500, 100, out _));
        snap = dg.GetSnapshot();
        Assert.False(snap.Alarms.HasFlag(DieselGeneratorAlarm.ReversePower));
        Assert.False(snap.Alarms.HasFlag(DieselGeneratorAlarm.Overload));
    }

    [Fact]
    public void Stop_FromConnected_UnloadsThenOpensThenCools()
    {
        var dg = BringToConnected(NewDevice(), p: 400, q: 100);
        StepSeconds(dg, 2);
        Assert.Equal(400, dg.GetSnapshot().OutputActivePowerKw, 6);

        Assert.True(dg.TryStop(out _));
        Assert.Equal(DieselGeneratorRunState.Unloading, dg.GetSnapshot().RunState);
        dg.Step(TimeSpan.FromSeconds(5));
        var mid = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Unloading, mid.RunState);
        Assert.True(mid.BreakerClosed);
        Assert.InRange(mid.OutputActivePowerKw, 150, 250);

        StepSeconds(dg, 5);
        var cooling = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Cooling, cooling.RunState);
        Assert.False(cooling.BreakerClosed);
        Assert.Equal(0, cooling.OutputActivePowerKw);
        Assert.True(cooling.EngineRunning);

        StepSeconds(dg, 4);
        var stopped = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Stopped, stopped.RunState);
        Assert.False(stopped.EngineRunning);
    }

    [Fact]
    public void Stop_DuringStarting_AbortsWithoutCooldown()
    {
        var dg = NewDevice();
        dg.TryStart(out _);
        dg.Step(TimeSpan.FromSeconds(1));
        Assert.True(dg.TryStop(out _));
        var snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Stopped, snap.RunState);
        Assert.False(snap.EngineRunning);
    }

    [Fact]
    public void Sync_WithPhaseOffset_PullsRotorIntoWindowBeforeClosing()
    {
        var cfg = FastConfig();
        cfg.InitialPhaseAngleDeg = 120;
        cfg.SyncConfirmSec = 0.5;
        cfg.SyncFrequencyToleranceHz = 0.2;
        var dg = NewDevice(cfg);
        BringToReady(dg);
        Assert.True(dg.GetSnapshot().StartCompleted);
        Assert.InRange(Math.Abs(dg.GetSnapshot().PhaseAngleErrorDeg), 119, 121);

        Assert.True(dg.TryRequestBreakerClose(out _));
        dg.Step(TimeSpan.FromSeconds(0.1));
        var pulling = dg.GetSnapshot();
        Assert.False(pulling.BreakerClosed);
        Assert.Equal(DieselGeneratorRunState.Ready, pulling.RunState);
        Assert.True(Math.Abs(pulling.PhaseAngleErrorDeg) < 120);

        bool closed = false;
        for (int i = 0; i < 40 && !closed; i++)
        {
            dg.Step(TimeSpan.FromSeconds(0.1));
            var snap = dg.GetSnapshot();
            closed = snap.RunState == DieselGeneratorRunState.Connected;
        }

        var connected = dg.GetSnapshot();
        Assert.True(closed);
        Assert.True(connected.BreakerClosed);
        Assert.InRange(Math.Abs(connected.PhaseAngleErrorDeg), 0, cfg.SyncPhaseAngleToleranceDeg);
    }

    [Fact]
    public void FaultInjection_WarningDoesNotTrip_ProtectionTripsAndResets()
    {
        var dg = BringToReady(NewDevice());

        Assert.True(dg.TryInjectFault(DieselGeneratorAlarm.FuelLow, out _));
        var warned = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Ready, warned.RunState);
        Assert.True(warned.Alarms.HasFlag(DieselGeneratorAlarm.FuelLow));

        Assert.True(dg.TryResetFault(out _));
        Assert.Equal(DieselGeneratorAlarm.None, dg.GetSnapshot().Alarms);

        Assert.True(dg.TryInjectFault(DieselGeneratorAlarm.LowOilPressure, out _));
        var faulted = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Fault, faulted.RunState);
        Assert.False(faulted.EngineRunning);
        Assert.False(faulted.StartCompleted);
        Assert.False(faulted.BreakerClosed);
        Assert.True(faulted.Alarms.HasFlag(DieselGeneratorAlarm.LowOilPressure));
        Assert.Equal(0, faulted.OutputActivePowerKw);

        Assert.True(dg.TryResetFault(out _));
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.Equal(DieselGeneratorAlarm.None, dg.GetSnapshot().Alarms);
    }

    [Fact]
    public void EmergencyStop_TripsFromConnected_AndRequiresReset()
    {
        var dg = BringToConnected(NewDevice(), p: 400, q: 0);
        StepSeconds(dg, 2);
        Assert.True(dg.GetSnapshot().OutputActivePowerKw > 0);

        Assert.True(dg.TryEmergencyStop(out _));
        var snap = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Fault, snap.RunState);
        Assert.True(snap.EmergencyStopActive);
        Assert.True(snap.Alarms.HasFlag(DieselGeneratorAlarm.EmergencyStop));
        Assert.False(snap.BreakerClosed);
        Assert.Equal(0, snap.OutputActivePowerKw);
        Assert.Equal(0, snap.GeneratorFrequencyHz);
        Assert.False(dg.TryStart(out _));

        Assert.True(dg.TryResetFault(out _));
        var reset = dg.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Stopped, reset.RunState);
        Assert.False(reset.EmergencyStopActive);
        Assert.Equal(DieselGeneratorAlarm.None, reset.Alarms);
    }

    [Fact]
    public void Metering_AccumulatesGeneratedEnergyAndRunningHours()
    {
        var cfg = FastConfig();
        cfg.RampKwPerSec = 0;
        var dg = BringToConnected(NewDevice(cfg), p: 600, q: 0);
        dg.Step(TimeSpan.FromSeconds(3600));
        var snap = dg.GetSnapshot();

        Assert.Equal(600, snap.OutputActivePowerKw, 6);
        Assert.InRange(snap.ActiveEnergyKwh, 599.9, 600.1);
        Assert.True(snap.RunningHours >= 1.0);
        Assert.Equal(1, snap.PowerFactor, 6);
        Assert.Equal(600, snap.ApparentPowerKva, 6);
        Assert.True(snap.OutputVoltageV > 100);
        Assert.True(snap.GeneratorFrequencyHz > 1);
    }

    [Fact]
    public void FaultInjection_RejectsEmptyOrCombinedFlags()
    {
        var dg = NewDevice();
        Assert.False(dg.TryInjectFault(DieselGeneratorAlarm.None, out _));
        Assert.False(dg.TryInjectFault(
            DieselGeneratorAlarm.LowOilPressure | DieselGeneratorAlarm.OverSpeed, out _));
        Assert.Equal(DieselGeneratorAlarm.None, dg.GetSnapshot().Alarms);
    }

    [Fact]
    public void InvalidConfiguration_IsRejected()
    {
        var cfg = FastConfig();
        cfg.RatedPowerFactor = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => NewDevice(cfg));

        cfg = FastConfig();
        cfg.MinActivePowerKw = 1500;
        Assert.Throws<ArgumentOutOfRangeException>(() => NewDevice(cfg));
    }
}
