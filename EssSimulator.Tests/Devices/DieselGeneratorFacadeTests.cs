using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.Mappers;

namespace EssSimulator.Tests.Devices;

public class DieselGeneratorFacadeTests : SimulatorHostTestBase
{
    private static EnergyStorageSystem CreateEss(bool withDiesel)
    {
        var cfg = new SimulatorConfig();
        if (withDiesel)
        {
            cfg.DieselGenerator = new DieselGeneratorConfig
            {
                StartDelaySec = 1,
                WarmupSec = 1,
                SyncConfirmSec = 0.5,
                CooldownSec = 1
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
        SimulatorHost.Instance.Register("ess", ess);
        return ess;
    }

    [Fact]
    public void LocalControl_StartsSetsPartialPowerAndStops()
    {
        using var ess = CreateEss(withDiesel: true);
        var dg = ess.DieselGenerator!;

        Assert.True(DeviceControlFacade.TryStartDieselGenerator(out _));
        Assert.Equal(DieselGeneratorRunState.Starting, dg.GetSnapshot().RunState);

        Assert.True(DeviceControlFacade.TrySetDieselPower(500, 100, out _));
        Assert.True(DeviceControlFacade.TrySetDieselPower(activePowerKw: 300, reactivePowerKvar: null, out _));
        var snap = dg.GetSnapshot();
        Assert.Equal(300, snap.RequestedActivePowerKw);
        Assert.Equal(100, snap.RequestedReactivePowerKvar);

        Assert.True(DeviceControlFacade.TryStopDieselGenerator(out _));
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
    }

    [Fact]
    public void LocalControl_WithoutConfiguredDiesel_ReturnsFailure()
    {
        using var ess = CreateEss(withDiesel: false);

        Assert.False(DeviceControlFacade.TryStartDieselGenerator(out var message));
        Assert.Contains("未配置柴发", message);
        Assert.False(DeviceControlFacade.TrySetDieselPower(null, null, out var emptyRequest));
        Assert.Contains("至少提供一项", emptyRequest);
    }

    [Fact]
    public void EssCommand_Dg_ControlsModelThroughSameFacade()
    {
        using var ess = CreateEss(withDiesel: true);
        var dg = ess.DieselGenerator!;
        var cmd = new EssCommand();

        Assert.True(cmd.Execute(new[] { "dg", "start" }).Success);
        Assert.Equal(DieselGeneratorRunState.Starting, dg.GetSnapshot().RunState);
        Assert.True(cmd.Execute(new[] { "dg", "power", "650" }).Success);
        Assert.True(cmd.Execute(new[] { "dg", "reactive", "-125" }).Success);
        Assert.Equal(650, dg.GetSnapshot().RequestedActivePowerKw);
        Assert.Equal(-125, dg.GetSnapshot().RequestedReactivePowerKvar);
        Assert.False(cmd.Execute(new[] { "dg", "breaker", "close" }).Success);
        Assert.False(dg.GetSnapshot().BreakerClosed);
        Assert.True(cmd.Execute(new[] { "dg", "stop" }).Success);
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.False(cmd.Execute(new[] { "dg", "reconnect" }).Success);
        Assert.True(cmd.Execute(new[] { "dg", "reset" }).Success);
    }

    [Fact]
    public void FacadeAndCli_EmergencyStopAndFaultInjection_FollowExternalGateAndReset()
    {
        using var ess = CreateEss(withDiesel: true);
        var dg = ess.DieselGenerator!;
        var cmd = new EssCommand();

        Assert.True(cmd.Execute(new[] { "dg", "start" }).Success);
        var t = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        ess.PlantEngine.Step(t, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);

        Assert.False(DeviceControlFacade.TryInjectDieselFault("NotAFault", out var bad));
        Assert.Contains("未知柴发故障", bad);
        Assert.True(DeviceControlFacade.TryInjectDieselFault("LowOilPressure", out _));
        Assert.Equal(DieselGeneratorRunState.Fault, dg.GetSnapshot().RunState);
        Assert.True(dg.GetSnapshot().Alarms.HasFlag(DieselGeneratorAlarm.LowOilPressure));
        Assert.True(cmd.Execute(new[] { "dg", "reset" }).Success);

        Assert.True(DeviceControlFacade.TryStartDieselGenerator(out _));
        Assert.True(DeviceControlFacade.TryEmergencyStopDieselGenerator(out _));
        Assert.True(dg.GetSnapshot().EmergencyStopActive);
        Assert.Equal(DieselGeneratorRunState.Fault, dg.GetSnapshot().RunState);
        Assert.True(cmd.Execute(new[] { "dg", "reset" }).Success);
        Assert.False(dg.GetSnapshot().EmergencyStopActive);
    }
}
