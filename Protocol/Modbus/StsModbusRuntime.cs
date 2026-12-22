using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.EssSimModelApi.Mappers;
using log4net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EssSimulator.Protocol.Modbus
{
    /// <summary>一台 simSts 的点读写口；生产走 ModbusSimServer，单测使用内存实现。</summary>
    public interface IStsPointPort
    {
        object? Read(string name);
        void Write(string name, object value);
    }

    public sealed class StsModbusPointPort : IStsPointPort
    {
        private readonly ModbusSimServer _server;

        public StsModbusPointPort(ModbusSimServer server) => _server = server;

        public object? Read(string name) => _server.ReadLivePoint(name);
        public void Write(string name, object value) =>
            _server.SetDataStoreByMesurePointName(name, value);
    }

    /// <summary>
    /// simStsN 点表桥接。遥控写入为高电平脉冲，统一转给 DeviceControlFacade；
    /// 多个命令同时为 1 按固定优先级只执行一个并复位全部命令寄存器，从不直接闭合通路。
    /// </summary>
    public sealed class StsModbusRuntime
    {
        public const string PointMapFile = StsProtocolLayout.PointMapFile;

        private static readonly string[] CommandPoints =
        {
            "TripCommand",
            "OpenCommand",
            "ResetCommand",
            "TransferACommand",
            "TransferBCommand",
            "AutoTransferEnableCommand",
            "AutoTransferDisableCommand",
            "AutoRetransferEnableCommand",
            "AutoRetransferDisableCommand"
        };

        private static bool ExecuteCommand(string point, string branchId)
        {
            switch (point)
            {
                case "TripCommand":
                    return DeviceControlFacade.TryTripSts(branchId, out _);
                case "OpenCommand":
                    return DeviceControlFacade.TryOpenSts(branchId, out _);
                case "ResetCommand":
                    return DeviceControlFacade.TryResetSts(branchId, out _);
                case "TransferACommand":
                    return DeviceControlFacade.TryTransferSts(branchId, "A", out _);
                case "TransferBCommand":
                    return DeviceControlFacade.TryTransferSts(branchId, "B", out _);
                case "AutoTransferEnableCommand":
                    return DeviceControlFacade.TrySetStsAutoTransfer(branchId, true, out _);
                case "AutoTransferDisableCommand":
                    return DeviceControlFacade.TrySetStsAutoTransfer(branchId, false, out _);
                case "AutoRetransferEnableCommand":
                    return DeviceControlFacade.TrySetStsAutoRetransfer(branchId, true, out _);
                case "AutoRetransferDisableCommand":
                    return DeviceControlFacade.TrySetStsAutoRetransfer(branchId, false, out _);
                default:
                    return false;
            }
        }

        public void RunCycle(string branchId, IStsPointPort? port)
        {
            if (port == null)
                return;

            bool hasCommand = false;
            foreach (var point in CommandPoints)
            {
                if (Math.Abs(ReadNumeric(port, point)) > 0.5)
                {
                    hasCommand = true;
                    break;
                }
            }

            if (hasCommand)
            {
                foreach (var point in CommandPoints)
                {
                    if (Math.Abs(ReadNumeric(port, point) - 1.0) >= 0.5)
                        continue;
                    ExecuteCommand(point, branchId);
                    break;
                }

                foreach (var point in CommandPoints)
                    port.Write(point, (ushort)0);
            }

            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null || !ess.TryGetStsBranch(branchId, out var branch))
                return;

            var snapshot = branch.GetSnapshot();
            var device = snapshot.Device;
            var allocation = snapshot.Allocation;
            port.Write("RunState", (ushort)(int)device.RunState);
            port.Write("ActiveSource", (ushort)(int)device.ActiveSource);
            port.Write("PreferredSource", (ushort)(int)device.PreferredSource);
            port.Write("PendingSource", (ushort)(int)device.PendingSource);
            port.Write("AutoTransferEnabled", (ushort)(device.AutoTransferEnabled ? 1 : 0));
            port.Write("AutoRetransferEnabled", (ushort)(device.AutoRetransferEnabled ? 1 : 0));
            port.Write("HoldOpen", (ushort)(device.HoldOpen ? 1 : 0));
            port.Write("AlarmWord", (ushort)((int)device.Alarms & 0xFFFF));
            port.Write("TransferCount", (ushort)Math.Clamp(device.TransferCount, 0, ushort.MaxValue));
            port.Write("SourceAQualified", (ushort)(device.SourceA.IsQualified ? 1 : 0));
            port.Write("SourceBQualified", (ushort)(device.SourceB.IsQualified ? 1 : 0));
            port.Write("SourceACanAcceptLoad", (ushort)(device.SourceA.CanAcceptLoad ? 1 : 0));
            port.Write("SourceBCanAcceptLoad", (ushort)(device.SourceB.CanAcceptLoad ? 1 : 0));
            port.Write("OutputVoltageV", (float)device.OutputLineVoltageV);
            port.Write("OutputFrequencyHz", (float)device.OutputFrequencyHz);
            port.Write("OutputCurrentA", (float)device.OutputLineCurrentA);
            port.Write("OutputActivePowerKw", (float)device.OutputActivePowerKw);
            port.Write("OutputReactivePowerKvar", (float)device.OutputReactivePowerKvar);
            port.Write("InputActivePowerKw", (float)device.InputActivePowerKw);
            port.Write("LossKw", (float)device.LossKw);
            port.Write("UnservedActivePowerKw", (float)allocation.UnservedActivePowerKw);
            port.Write("SourceAVoltageV", (float)device.SourceA.LineVoltageV);
            port.Write("SourceAFrequencyHz", (float)device.SourceA.FrequencyHz);
            port.Write("SourceBVoltageV", (float)device.SourceB.LineVoltageV);
            port.Write("SourceBFrequencyHz", (float)device.SourceB.FrequencyHz);
        }

        private static double ReadNumeric(IStsPointPort port, string name)
        {
            try
            {
                var raw = port.Read(name);
                return raw == null ? 0 : Convert.ToDouble(raw);
            }
            catch
            {
                return 0;
            }
        }
    }

    /// <summary>每个配置的 STS 支路刷新自己的 simStsN 从站。</summary>
    public sealed class StsModbusHostedService : BackgroundService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(StsModbusHostedService));
        private readonly SimulatorConfig _cfg;
        private readonly StsModbusRuntime _runtime = new();

        public StsModbusHostedService(IOptions<SimulatorConfig> options) => _cfg = options.Value;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var branchIds = StsProtocolLayout.EnumerateBranchIds(_cfg);
            if (branchIds.Count == 0)
                return;

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    for (int i = 0; i < branchIds.Count; i++)
                    {
                        string serverName = StsProtocolLayout.ServerName(i);
                        var server = SimulatorHost.Instance.Get<ModbusSimServer>(serverName);
                        if (server != null)
                            _runtime.RunCycle(branchIds[i], new StsModbusPointPort(server));
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("STS Modbus 桥接周期异常", ex);
                }
            }
        }
    }
}
