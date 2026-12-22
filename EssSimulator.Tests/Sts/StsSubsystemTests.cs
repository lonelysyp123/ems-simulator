using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsSubsystemTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed class RecordingZone : IStsSupplyZone
    {
        public RecordingZone(string zoneId, StsSourceReading reading)
        {
            ZoneId = zoneId;
            Reading = reading;
        }

        public string ZoneId { get; }
        public StsSourceReading Reading { get; set; }
        public List<StsPowerDraw> Draws { get; } = new();

        public StsSourceReading Read(DateTime simulationTime, TimeSpan elapsed) => Reading;

        public void ApplyPowerDraw(StsPowerDraw draw) => Draws.Add(draw);
    }

    private static RecordingZone Zone(string id, double v = 690, double f = 50, bool accept = true) =>
        new(id, new StsSourceReading(true, v, f, accept));

    [Fact]
    public void Step_ReadsBothZones_ThenChargesOnlySelectedZone()
    {
        var zoneA = Zone("utility-35kv");
        var zoneB = Zone("island-dg-ess", v: 675, f: 49.8, accept: false);
        var config = new StsDeviceConfig
        {
            RatedCurrentA = 500,
            RatedConductionLossKw = 5
        };
        var device = new StsDevice("sts1", config);
        var subsystem = new StsSubsystem(zoneA, zoneB, device);

        var onA = subsystem.Step(T0, TimeSpan.FromSeconds(1), 300, 100);

        Assert.Equal(StsRunState.OnA, onA.Device.RunState);
        Assert.Equal(1, zoneA.Draws.Count);
        Assert.Equal(1, zoneB.Draws.Count);
        Assert.Equal(onA.Device.InputActivePowerKw, zoneA.Draws[^1].ActivePowerKw, 9);
        Assert.Equal(100, zoneA.Draws[^1].ReactivePowerKvar, 9);
        Assert.Equal(0, zoneB.Draws[^1].ActivePowerKw);
        Assert.Equal(0, zoneB.Draws[^1].ReactivePowerKvar);
        Assert.Equal(300, onA.Allocation.Output.ActivePowerKw);
        Assert.True(onA.Device.LossKw > 0);

        // A 失电；同一步 B 虽有电压频率但 CanAcceptLoad=false，不能带载。
        zoneA.Reading = new StsSourceReading(false, 0, 0, false);
        var lost = subsystem.Step(T0.AddSeconds(1), TimeSpan.FromSeconds(1), 300, 100);
        Assert.Equal(StsRunState.Isolated, lost.Device.RunState);
        Assert.Equal(0, zoneA.Draws[^1].ActivePowerKw);
        Assert.Equal(0, zoneB.Draws[^1].ActivePowerKw);
        Assert.Equal(300, lost.Allocation.UnservedActivePowerKw);
        Assert.Equal(100, lost.Allocation.UnservedReactivePowerKvar);

        // B 给出接载许可后，负载及损耗只记到 B。
        zoneB.Reading = new StsSourceReading(true, 675, 49.8, true);
        var onB = subsystem.Step(T0.AddSeconds(2), TimeSpan.FromSeconds(1), 300, 100);
        Assert.Equal(StsRunState.OnB, onB.Device.RunState);
        Assert.Equal(0, onB.Allocation.SourceA.ActivePowerKw);
        Assert.Equal(onB.Device.InputActivePowerKw, onB.Allocation.SourceB.ActivePowerKw, 9);
        Assert.Equal(0, zoneA.Draws[^1].ActivePowerKw);
        Assert.Equal(onB.Device.InputActivePowerKw, zoneB.Draws[^1].ActivePowerKw, 9);
        Assert.Equal(675, onB.Device.OutputLineVoltageV);
        Assert.Equal(49.8, onB.Device.OutputFrequencyHz);
    }

    [Fact]
    public void Commands_GoThroughTheSameDevice_AndSnapshotReflectsPhysicalResult()
    {
        var zoneA = Zone("A");
        var zoneB = Zone("B", 675, 49.8);
        var subsystem = new StsSubsystem(zoneA, zoneB, new StsDevice("sts1", new StsDeviceConfig()));
        subsystem.Step(T0, TimeSpan.FromSeconds(1), 100);
        Assert.Equal(StsSourceId.A, subsystem.GetSnapshot().Device.ActiveSource);
        Assert.False(subsystem.Device.GetSnapshot().HoldOpen);

        Assert.True(subsystem.Device.Open().Accepted);
        Assert.Equal(StsRunState.Isolated, subsystem.Device.GetSnapshot().RunState);
        var immediate = subsystem.GetSnapshot();
        Assert.Equal(StsRunState.Isolated, immediate.Device.RunState);
        Assert.Equal(0, immediate.Allocation.SourceA.ActivePowerKw);
        Assert.Equal(100, immediate.Allocation.UnservedActivePowerKw);
        var held = subsystem.Step(T0.AddSeconds(1), TimeSpan.FromSeconds(1), 100);
        Assert.Equal(StsRunState.Isolated, held.Device.RunState);
        Assert.Equal(0, held.Allocation.SourceA.ActivePowerKw);
        Assert.Equal(0, held.Allocation.SourceB.ActivePowerKw);
        Assert.Equal(100, held.Allocation.UnservedActivePowerKw);
        Assert.Equal(0, zoneA.Draws[^1].ActivePowerKw);

        subsystem.Device.RequestTransfer(StsSourceId.B);
        var onB = subsystem.Step(T0.AddSeconds(2), TimeSpan.FromSeconds(1), 100);
        Assert.Equal(StsRunState.OnB, onB.Device.RunState);
        Assert.Equal(StsSourceId.B, subsystem.GetSnapshot().Device.ActiveSource);
        Assert.True(onB.Device.LossKw >= 0);
    }

    [Fact]
    public void Constructor_RejectsMissingOrDuplicateZoneIdentity()
    {
        var device = new StsDevice("sts1", new StsDeviceConfig());
        Assert.Throws<ArgumentNullException>(() => new StsSubsystem(null!, Zone("B"), device));
        Assert.Throws<ArgumentNullException>(() => new StsSubsystem(Zone("A"), null!, device));
        Assert.Throws<ArgumentNullException>(() => new StsSubsystem(Zone("A"), Zone("B"), null!));
        Assert.Throws<ArgumentException>(() => new StsSubsystem(Zone("same"), Zone("SAME"), device));
        Assert.Throws<ArgumentException>(() => new StsSubsystem(Zone(" "), Zone("B"), device));
    }
}
