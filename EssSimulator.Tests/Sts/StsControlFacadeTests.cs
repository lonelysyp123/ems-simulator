using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.EssSimModelApi.Mappers;

namespace EssSimulator.Tests.Sts;

public class StsControlFacadeTests : SimulatorHostTestBase
{
    private static EnergyStorageSystem CreateEss(bool configured = true)
    {
        var cfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() }
        };
        if (configured)
        {
            cfg.StsBranches.Add(new StsBranchRuntimeConfig
            {
                Id = "sts1",
                SourceABusId = RuntimeBusIds.Unit690(0),
                SourceBBusId = RuntimeBusIds.Unit690(1),
                ProtectedLoadActivePowerKw = 100,
                Device = new StsDeviceConfig { Name = "1# STS" }
            });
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
    public void Commands_GoThroughGateAndDeviceInterlocks()
    {
        using var ess = CreateEss();
        var branch = Assert.Single(ess.StsBranches);
        var device = branch.Device;
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var onA = device.Step(t0, TimeSpan.FromSeconds(1),
            new StsSourceReading(true, 690, 50, true),
            new StsSourceReading(true, 675, 49.8, true),
            100);
        Assert.Equal(StsRunState.OnA, onA.RunState);

        Assert.False(DeviceControlFacade.TryTransferSts("sts1", "None", out var badTarget));
        Assert.Contains("A 或 B", badTarget);
        Assert.False(DeviceControlFacade.TryTransferSts("sts1", "1", out _));
        Assert.True(DeviceControlFacade.TryTransferSts("sts1", "B", out _));
        Assert.Equal(StsRunState.Isolated, device.GetSnapshot().RunState);
        Assert.Equal(StsSourceId.B, device.GetSnapshot().PendingSource);

        Assert.True(DeviceControlFacade.TrySetStsAutoTransfer("sts1", false, out _));
        Assert.False(device.GetSnapshot().AutoTransferEnabled);
        Assert.True(DeviceControlFacade.TrySetStsAutoRetransfer("sts1", true, out _));
        Assert.True(device.GetSnapshot().AutoRetransferEnabled);

        Assert.True(DeviceControlFacade.TryResetSts("sts1", out _));
        Assert.Equal(StsRunState.Isolated, device.GetSnapshot().RunState);
        Assert.True(device.GetSnapshot().HoldOpen);

        Assert.True(DeviceControlFacade.TryTripSts("sts1", out _));
        Assert.Equal(StsRunState.LockedOut, device.GetSnapshot().RunState);
        Assert.False(DeviceControlFacade.TryOpenSts("sts1", out var locked));
        Assert.Contains("故障锁存", locked);
        Assert.True(DeviceControlFacade.TryResetSts("sts1", out _));

        ExternalControlGate.TryOccupy(ExternalControlOwner.EmsStrategy, out _);
        Assert.False(DeviceControlFacade.TryOpenSts("sts1", out var blocked));
        Assert.Contains("EMS 策略占用", blocked);
        ExternalControlGate.Reset();

        Assert.True(DeviceControlFacade.TryOpenSts("sts1", out _));
        Assert.True(DeviceControlFacade.TryTripSts("sts1", out _));
    }

    [Fact]
    public void UnconfiguredBranch_IsRejected()
    {
        using var ess = CreateEss(configured: false);
        Assert.False(DeviceControlFacade.TryOpenSts("sts1", out var message));
        Assert.Contains("未配置 STS", message);
        Assert.False(DeviceControlFacade.TryTransferSts("sts1", "A", out _));
    }

    [Fact]
    public void EssCommand_Sts_ControlsBranchAndReportsPhysicalSnapshot()
    {
        using var ess = CreateEss();
        var device = ess.StsBranches[0].Device;
        var cmd = new EssCommand();

        Assert.False(cmd.Execute(new[] { "sts" }).Success);
        Assert.False(cmd.Execute(new[] { "sts", "sts1" }).Success);
        Assert.False(cmd.Execute(new[] { "sts", "sts1", "transfer" }).Success);
        Assert.False(cmd.Execute(new[] { "sts", "missing", "status" }).Success);

        var listed = cmd.Execute(new[] { "sts", "list" });
        Assert.True(listed.Success);
        Assert.Contains("sts1", listed.Message);

        Assert.True(cmd.Execute(new[] { "sts", "sts1", "transfer", "B" }).Success);
        Assert.Equal(StsRunState.Isolated, device.GetSnapshot().RunState);
        Assert.Equal(StsSourceId.B, device.GetSnapshot().PendingSource);
        var status = cmd.Execute(new[] { "sts", "sts1", "status" });
        Assert.True(status.Success);
        Assert.Contains("pending=B", status.Message);

        Assert.True(cmd.Execute(new[] { "sts", "sts1", "auto", "off" }).Success);
        Assert.False(device.GetSnapshot().AutoTransferEnabled);
        Assert.True(cmd.Execute(new[] { "sts", "sts1", "retransfer", "on" }).Success);
        Assert.True(device.GetSnapshot().AutoRetransferEnabled);
        Assert.False(cmd.Execute(new[] { "sts", "sts1", "auto", "maybe" }).Success);

        Assert.True(cmd.Execute(new[] { "sts", "sts1", "trip" }).Success);
        Assert.Equal(StsRunState.LockedOut, device.GetSnapshot().RunState);
        Assert.True(cmd.Execute(new[] { "sts", "sts1", "reset" }).Success);
        Assert.Equal(StsRunState.Isolated, device.GetSnapshot().RunState);
        Assert.True(cmd.Execute(new[] { "sts", "sts1", "open" }).Success);
    }
}
