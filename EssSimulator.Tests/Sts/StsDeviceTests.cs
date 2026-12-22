using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsDeviceTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static StsSourceReading Healthy(
        double voltageV = 690,
        double frequencyHz = 50,
        bool canAcceptLoad = true) =>
        new(true, voltageV, frequencyHz, canAcceptLoad);

    private static StsDevice NewDevice(
        StsDeviceConfig? config = null,
        StsVoltageProfile? profile = null)
    {
        config ??= new StsDeviceConfig();
        profile ??= StsVoltageProfileCatalog.Get(config.VoltageProfileId);
        return new StsDevice("sts1", config, profile);
    }

    private static StsSnapshot Step(
        StsDevice device,
        ref int step,
        StsSourceReading a,
        StsSourceReading b,
        double seconds = 1,
        double pKw = 0,
        double qKvar = 0)
    {
        var snapshot = device.Step(
            T0.AddSeconds(step++),
            TimeSpan.FromSeconds(seconds),
            a, b, pKw, qKvar);
        Assert.False(snapshot.RunState == StsRunState.OnA && snapshot.ActiveSource == StsSourceId.B);
        Assert.False(snapshot.RunState == StsRunState.OnB && snapshot.ActiveSource == StsSourceId.A);
        return snapshot;
    }

    private static StsDevice DeviceOnA(out int step)
    {
        var device = NewDevice();
        step = 0;
        var active = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.OnA, active.RunState);
        return device;
    }

    [Fact]
    public void AutoSelectsPreferred_OnlyAfterQualificationWindow()
    {
        var device = NewDevice();
        int step = 0;

        var first = Step(device, ref step, Healthy(), Healthy(), seconds: 0.1);
        Assert.Equal(StsRunState.Isolated, first.RunState);
        Assert.False(first.SourceA.IsQualified);

        var second = Step(device, ref step, Healthy(), Healthy(), seconds: 0.1);
        Assert.False(second.SourceA.IsQualified);

        var third = Step(device, ref step, Healthy(), Healthy(), seconds: 0.1);
        Assert.True(third.SourceA.IsQualified);
        Assert.Equal(StsRunState.OnA, third.RunState);
        Assert.Equal(StsSourceId.A, third.ActiveSource);
        Assert.Equal(0, third.TransferCount);
    }

    [Fact]
    public void OutputFollowsSelectedSource_AndLossIsChargedToInput()
    {
        var config = new StsDeviceConfig
        {
            RatedCurrentA = 500,
            RatedConductionLossKw = 5
        };
        var device = NewDevice(config);
        int step = 0;
        var active = Step(device, ref step, Healthy(), Healthy(675, 49.8, false),
            pKw: 300, qKvar: 100);

        Assert.Equal(StsRunState.OnA, active.RunState);
        Assert.Equal(690, active.OutputLineVoltageV);
        Assert.Equal(50, active.OutputFrequencyHz);
        Assert.Equal(300, active.OutputActivePowerKw);
        Assert.Equal(100, active.OutputReactivePowerKvar);
        double expectedCurrent = Math.Sqrt(300 * 300 + 100 * 100) * 1000
            / (ElectricalConventions.Sqrt3 * 690);
        Assert.Equal(expectedCurrent, active.OutputLineCurrentA, 6);
        Assert.Equal(5 * Math.Pow(expectedCurrent / 500, 2), active.LossKw, 6);
        Assert.Equal(active.OutputActivePowerKw + active.LossKw, active.InputActivePowerKw, 6);
        Assert.Equal(675, active.SourceB.LineVoltageV);
    }

    [Fact]
    public void LostActiveSource_OpensThenWaitsForBToAcceptLoad()
    {
        var device = NewDevice();
        int step = 0;
        Step(device, ref step, Healthy(), Healthy(675, 49.8, canAcceptLoad: false), pKw: 200);

        // B 电压频率合格，但没有接载许可，不能切过去。
        var lostA = Step(device, ref step,
            Healthy(0, 0, false), Healthy(675, 49.8, canAcceptLoad: false), pKw: 200);
        Assert.Equal(StsRunState.Isolated, lostA.RunState);
        Assert.Equal(StsSourceId.None, lostA.ActiveSource);
        Assert.Equal(StsSourceId.B, lostA.PendingSource);
        Assert.Equal(StsAlarm.ActiveSourceLost, lostA.Alarms & StsAlarm.ActiveSourceLost);
        Assert.True(lostA.SourceB.IsQualified);
        Assert.False(lostA.IsOutputEnergized);
        Assert.Equal(0, lostA.OutputActivePowerKw);

        var blocked = Step(device, ref step,
            Healthy(0, 0, false), Healthy(675, 49.8, canAcceptLoad: false), pKw: 200);
        Assert.Equal(StsRunState.Isolated, blocked.RunState);
        Assert.Equal(0, blocked.OutputLineCurrentA);

        // B 明确允许接载后才闭合；这是本次从 A 到 B 的转移。
        var onB = Step(device, ref step,
            Healthy(0, 0, false), Healthy(675, 49.8, canAcceptLoad: true), pKw: 200, qKvar: 50);
        Assert.Equal(StsRunState.OnB, onB.RunState);
        Assert.Equal(StsSourceId.B, onB.ActiveSource);
        Assert.Equal(1, onB.TransferCount);
        Assert.Equal(675, onB.OutputLineVoltageV);
        Assert.Equal(49.8, onB.OutputFrequencyHz);
        Assert.Equal(StsTransitionReason.AutomaticSourceLost, onB.LastTransitionReason);
        Assert.True(onB.LastTransferElapsedSec > 0);
    }

    [Fact]
    public void Hysteresis_PreventsPickupNearThreshold_ButKeepsQualifiedSource()
    {
        var neverQualified = NewDevice();
        int step = 0;
        for (int i = 0; i < 10; i++)
            Step(neverQualified, ref step,
                Healthy(0.88 * 690), Healthy(0, 0, false), seconds: 0.2);
        var snapshot = neverQualified.GetSnapshot();
        Assert.Equal(StsRunState.Isolated, snapshot.RunState);
        Assert.False(snapshot.SourceA.IsQualified);

        var qualified = DeviceOnA(out step);
        var held = Step(qualified, ref step, Healthy(0.88 * 690), Healthy(0, 0, false), seconds: 0.2);
        Assert.True(held.SourceA.IsQualified);
        Assert.Equal(StsRunState.OnA, held.RunState);

        // 0.84 pu 低于退出窗口 0.85 pu，确认 0.1 s 后才断开。
        Step(qualified, ref step, Healthy(0.84 * 690), Healthy(0, 0, false), seconds: 0.2);
        var opened = qualified.GetSnapshot();
        Assert.False(opened.SourceA.IsQualified);
        Assert.Equal(StsRunState.Isolated, opened.RunState);
    }

    [Fact]
    public void ManualTransfer_BreaksBeforeMake_AndWaitsForUnavailableTarget()
    {
        var device = DeviceOnA(out int step);
        var commanded = device.RequestTransfer(StsSourceId.B);
        Assert.True(commanded.Accepted);
        Assert.Equal(StsRunState.Isolated, device.GetSnapshot().RunState);
        Assert.Equal(StsSourceId.B, device.GetSnapshot().PendingSource);

        var waiting = Step(device, ref step, Healthy(), Healthy(0, 0, false), pKw: 100);
        Assert.Equal(StsRunState.Isolated, waiting.RunState);
        Assert.Equal(StsSourceId.None, waiting.ActiveSource);
        Assert.Equal(StsSourceId.B, waiting.PendingSource);
        Assert.Equal(0, waiting.OutputActivePowerKw);

        var onB = Step(device, ref step,
            Healthy(), Healthy(675, 49.8, canAcceptLoad: true), pKw: 100);
        Assert.Equal(StsRunState.OnB, onB.RunState);
        Assert.Equal(1, onB.TransferCount);
        Assert.Equal(StsTransitionReason.ManualTransfer, onB.LastTransitionReason);
        Assert.Equal(StsSourceId.B, onB.PreferredSource);
    }

    [Fact]
    public void AutoRetransfer_IsDisabledByDefault_AndWaitsForDelayWhenEnabled()
    {
        var without = NewDevice();
        int step = 0;
        Step(without, ref step, Healthy(), Healthy());
        Step(without, ref step, Healthy(0, 0, false), Healthy(), pKw: 100);
        Step(without, ref step, Healthy(0, 0, false), Healthy(), pKw: 100);
        var stayedB = Step(without, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.OnB, stayedB.RunState);
        Assert.Equal(StsSourceId.B, stayedB.ActiveSource);

        var device = NewDevice(new StsDeviceConfig
        {
            AutoRetransferEnabled = true,
            AutoRetransferDelaySec = 5
        });
        step = 0;
        Step(device, ref step, Healthy(), Healthy());
        Step(device, ref step, Healthy(0, 0, false), Healthy(), pKw: 100);
        Step(device, ref step, Healthy(0, 0, false), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.OnB, device.GetSnapshot().RunState);

        for (int i = 0; i < 4; i++)
        {
            var stillB = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
            Assert.Equal(StsRunState.OnB, stillB.RunState);
        }

        var retransferStart = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.Isolated, retransferStart.RunState);
        Assert.Equal(StsSourceId.A, retransferStart.PendingSource);
        var backOnA = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.OnA, backOnA.RunState);
        Assert.Equal(2, backOnA.TransferCount);
        Assert.Equal(StsTransitionReason.AutomaticRetransfer, backOnA.LastTransitionReason);
    }

    [Fact]
    public void Open_IsAHold_NotAOneStepPulse()
    {
        var device = DeviceOnA(out int step);
        Assert.True(device.Open().Accepted);
        var isolated = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.Isolated, isolated.RunState);
        Assert.True(isolated.HoldOpen);
        Assert.Equal(0, isolated.OutputActivePowerKw);

        var stillOpen = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.Isolated, stillOpen.RunState);

        Assert.True(device.RequestTransfer(StsSourceId.A).Accepted);
        var closed = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.OnA, closed.RunState);
        Assert.False(closed.HoldOpen);
        Assert.Equal(0, closed.TransferCount);
    }

    [Fact]
    public void Trip_LatchesOpen_ResetDoesNotAutoReclose()
    {
        var device = DeviceOnA(out int step);
        Assert.True(device.Trip("test trip").Accepted);
        var trip = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.LockedOut, trip.RunState);
        Assert.Equal(StsAlarm.EmergencyTrip, trip.Alarms & StsAlarm.EmergencyTrip);
        Assert.False(trip.IsOutputEnergized);
        Assert.False(device.RequestTransfer(StsSourceId.A).Accepted);

        Assert.True(device.Reset().Accepted);
        var reset = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.Isolated, reset.RunState);
        Assert.Equal(StsAlarm.None, reset.Alarms);
        Assert.True(reset.HoldOpen);

        Assert.True(device.RequestTransfer(StsSourceId.A).Accepted);
        var closed = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.OnA, closed.RunState);
    }

    [Fact]
    public void AutoTransferDisabled_RequiresManualRequest_AndCanBeReenabled()
    {
        var device = NewDevice(new StsDeviceConfig { AutoTransferEnabled = false });
        int step = 0;
        var idle = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.Isolated, idle.RunState);

        device.RequestTransfer(StsSourceId.A);
        var onA = Step(device, ref step, Healthy(), Healthy());
        Assert.Equal(StsRunState.OnA, onA.RunState);

        var lost = Step(device, ref step, Healthy(0, 0, false), Healthy());
        Assert.Equal(StsRunState.Isolated, lost.RunState);
        Assert.Equal(StsSourceId.None, lost.PendingSource);

        var remainsOpen = Step(device, ref step, Healthy(0, 0, false), Healthy());
        Assert.Equal(StsRunState.Isolated, remainsOpen.RunState);

        device.SetAutoTransfer(true);
        var onB = Step(device, ref step, Healthy(0, 0, false), Healthy());
        Assert.Equal(StsRunState.OnB, onB.RunState);
    }

    [Fact]
    public void Profiles_DriveDifferentTimingAndPoleRules()
    {
        var lv380 = NewDevice(new StsDeviceConfig
        {
            VoltageProfileId = StsVoltageProfileCatalog.Lv380Id,
            PreferredSource = StsSourceId.A
        });
        var lv690 = NewDevice(new StsDeviceConfig
        {
            VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
            PreferredSource = StsSourceId.A
        });

        int step1 = 0;
        int step2 = 0;
        // 380 V 档案在 0.2 s 内达到投入确认，690 V 需要 0.3 s。
        var first380 = Step(lv380, ref step1, Healthy(380, 50), Healthy(380, 50), seconds: 0.25);
        var first690 = Step(lv690, ref step2, Healthy(690, 50), Healthy(690, 50), seconds: 0.25);
        Assert.Equal(StsRunState.OnA, first380.RunState);
        Assert.Equal(StsRunState.Isolated, first690.RunState);
        Assert.Equal(4, first380.PoleCount);
        Assert.Equal(3, first690.PoleCount);

        Assert.Throws<ArgumentException>(() => new StsDevice("bad", new StsDeviceConfig
        {
            VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
            PoleCount = 4
        }));
        Assert.Throws<ArgumentException>(() => new StsDevice("bad", new StsDeviceConfig
        {
            VoltageProfileId = "no-such-profile"
        }));
    }

    [Fact]
    public void PowerAllocator_ChargesOnlyTheSelectedSource_AndTracksUnservedLoad()
    {
        var config = new StsDeviceConfig
        {
            RatedCurrentA = 500,
            RatedConductionLossKw = 5
        };
        var device = NewDevice(config);
        int step = 0;
        var onA = Step(device, ref step, Healthy(), Healthy(675, 49.8, false), pKw: 300, qKvar: 100);
        var allocationA = StsPowerFlowAllocator.Allocate(onA);

        Assert.Equal(onA.InputActivePowerKw, allocationA.SourceA.ActivePowerKw, 9);
        Assert.Equal(100, allocationA.SourceA.ReactivePowerKvar, 9);
        Assert.Equal(0, allocationA.SourceB.ActivePowerKw);
        Assert.Equal(0, allocationA.SourceB.ReactivePowerKvar);
        Assert.Equal(300, allocationA.Output.ActivePowerKw, 9);
        Assert.True(allocationA.LossKw > 0);
        Assert.Equal(0, allocationA.UnservedActivePowerKw);
        Assert.Equal(0, allocationA.UnservedReactivePowerKvar);

        var lost = Step(device, ref step,
            Healthy(0, 0, false), Healthy(675, 49.8, canAcceptLoad: false), pKw: 300, qKvar: 100);
        var unserved = StsPowerFlowAllocator.Allocate(lost);
        Assert.Equal(0, unserved.SourceA.ActivePowerKw);
        Assert.Equal(0, unserved.SourceB.ActivePowerKw);
        Assert.Equal(0, unserved.Output.ActivePowerKw);
        Assert.Equal(300, unserved.UnservedActivePowerKw);
        Assert.Equal(100, unserved.UnservedReactivePowerKvar);

        var onB = Step(device, ref step,
            Healthy(0, 0, false), Healthy(675, 49.8, canAcceptLoad: true), pKw: 300, qKvar: 100);
        var allocationB = StsPowerFlowAllocator.Allocate(onB);
        Assert.Equal(0, allocationB.SourceA.ActivePowerKw);
        Assert.Equal(onB.InputActivePowerKw, allocationB.SourceB.ActivePowerKw, 9);
        Assert.Equal(0, allocationB.UnservedActivePowerKw);
    }

    [Fact]
    public void DisablingAutoTransfer_DoesNotCancelAnExplicitManualRequest()
    {
        var device = DeviceOnA(out int step);
        device.RequestTransfer(StsSourceId.B);
        device.SetAutoTransfer(false);
        var waiting = Step(device, ref step, Healthy(), Healthy(), pKw: 100);
        Assert.Equal(StsRunState.OnB, waiting.RunState);
        Assert.Equal(StsSourceId.B, waiting.ActiveSource);
    }

    [Fact]
    public void CustomProfile_IsValidatedBeforeUse()
    {
        var invalid = new StsVoltageProfile
        {
            Id = "bad-profile",
            DisplayName = "bad",
            NominalLineVoltageV = 690,
            NominalFrequencyHz = 50,
            QualifyVoltageMinPu = double.NaN,
            QualifyVoltageMaxPu = 1.1,
            DropoutVoltageMinPu = 0.85,
            DropoutVoltageMaxPu = 1.15,
            QualifyFrequencyMinHz = 47.5,
            QualifyFrequencyMaxHz = 52.5,
            DropoutFrequencyMinHz = 47,
            DropoutFrequencyMaxHz = 53,
            QualifyConfirmSec = 0.3,
            DropoutConfirmSec = 0.1,
            MinOpenIntervalSec = 0.03,
            AllowedPoleCounts = new[] { 3 },
            DefaultPoleCount = 3
        };
        Assert.Throws<ArgumentException>(() => new StsDevice(
            "bad",
            new StsDeviceConfig { VoltageProfileId = invalid.Id },
            invalid));
    }
}
