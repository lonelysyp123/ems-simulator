using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Pv;

namespace EssSimulator.Tests.Pv;

public class PvReactiveCapabilityTests
{
    private static PvInverterConfig Config() => new()
    {
        RatedPowerKw = 320,
        MaxPowerKw = 352,
        RatedReactivePowerKvar = 80,
        RampSlope = 1000,
        RampIntervalMs = 100
    };

    [Fact]
    public void RatedReactivePower_IsEnforcedByDirectSetterCommandAndProtocolSetter()
    {
        var inv = new PvInverterDevice("pv.inv1", Config());

        Assert.Equal(80, inv.RatedReactivePowerKvar);
        inv.ReactivePowerSettingKvar = 1000;
        Assert.Equal(80, inv.ReactivePowerSettingKvar);
        inv.ReactivePowerSettingKvar = -1000;
        Assert.Equal(-80, inv.ReactivePowerSettingKvar);

        inv.SetPowerCommand(100, 500);
        Assert.Equal(80, inv.ReactivePowerSettingKvar);
        Assert.Equal(100, inv.ActivePowerSettingKw);
        inv.SetPowerCommand(100, -500);
        Assert.Equal(-80, inv.ReactivePowerSettingKvar);

        inv.Protocol.ReactivePowerSettingKvar = 500;
        Assert.Equal(80, inv.Protocol.ReactivePowerSettingKvar);
        inv.Protocol.ReactivePowerSettingKvar = -500;
        Assert.Equal(-80, inv.Protocol.ReactivePowerSettingKvar);
        Assert.Equal(-80000, inv.Protocol.ReactivePowerSettingVar, 3);
    }

    [Fact]
    public void LoggerReactiveCommands_UseUnitRatedReactivePower_NotActivePowerRating()
    {
        var unit = new PvUnitDevice("pv1", new PvUnitConfig
        {
            InverterCount = 2,
            Inverter = Config()
        });
        Assert.Equal(160, unit.RatedReactivePowerKvar);

        unit.Logger.SubarrayReactivePowerKvar = 1000;
        Assert.Equal(160, unit.Logger.SubarrayReactivePowerKvar);
        unit.Logger.SubarrayReactivePowerKvar = -1000;
        Assert.Equal(-160, unit.Logger.SubarrayReactivePowerKvar);

        unit.Logger.SubarrayReactivePowerPercent = 25;
        Assert.Equal(40, unit.Logger.SubarrayReactivePowerKvar);
        Assert.All(unit.Inverters, inv => Assert.Equal(20, inv.ReactivePowerSettingKvar));
    }

    [Fact]
    public void ActualReactiveOutput_RemainsWithinRatedQ_AfterRamp()
    {
        var inv = new PvInverterDevice("pv.inv1", Config());
        inv.SyncExternalRunCommand(true);
        inv.UpdateGridState(690, 50, true);
        inv.SetPowerCommand(100, 500);
        var t = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 20; i++)
            inv.Update(1000, 25, t.AddSeconds(i), TimeSpan.FromSeconds(1));

        Assert.InRange(inv.GetCurrentState().ReactivePower, 79.99, 80.001);
        Assert.Equal(80, inv.ReactivePowerSettingKvar);
    }
}
