using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Propagation;
using EssSimulator.EssSimModelApi.Mappers;
using log4net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EssSimulator.Protocol.Modbus
{
    /// <summary>柴发 Modbus 点读写口；生产走 <see cref="ModbusSimServer"/>，单测可注入内存实现。</summary>
    public interface IDieselGeneratorPointPort
    {
        object? Read(string name);
        void Write(string name, object value);
    }

    public sealed class DieselGeneratorModbusPointPort : IDieselGeneratorPointPort
    {
        private readonly ModbusSimServer _server;

        public DieselGeneratorModbusPointPort(ModbusSimServer server) => _server = server;

        public object? Read(string name) => _server.ReadLivePoint(name);
        public void Write(string name, object value) =>
            _server.SetDataStoreByMesurePointName(name, value);
    }

    /// <summary>
    /// simDg1 点表桥接：三个必需点（StartStatus/StartCommand/StopCommand）与可选计量/故障点。
    /// 启停命令为高电平脉冲：读到 1 后执行本地门面命令，并在同一周期写回 0；两路同时为 1 时停机优先。
    /// 孤岛建压/带载由设备与站级负荷控制器执行，本类只桥接只读遥测和启停脉冲。
    /// </summary>
    public sealed class DieselGeneratorModbusRuntime
    {
        public const string ServerName = "simDg1";
        public const string PointMapFile = "dg.csv";
        public const string StartStatusPoint = "StartStatus";
        public const string StartCommandPoint = "StartCommand";
        public const string StopCommandPoint = "StopCommand";

        private static readonly (string Name, DieselGeneratorAlarm Alarm)[] AlarmPoints =
        {
            ("LowOilPressure", DieselGeneratorAlarm.LowOilPressure),
            ("HighCoolantTemp", DieselGeneratorAlarm.HighCoolantTemp),
            ("OverSpeed", DieselGeneratorAlarm.OverSpeed),
            ("OverVoltage", DieselGeneratorAlarm.OverVoltage),
            ("UnderVoltage", DieselGeneratorAlarm.UnderVoltage),
            ("OverFrequency", DieselGeneratorAlarm.OverFrequency),
            ("UnderFrequency", DieselGeneratorAlarm.UnderFrequency),
            ("OverCurrent", DieselGeneratorAlarm.OverCurrent),
            ("BreakerFailure", DieselGeneratorAlarm.BreakerFailure),
            ("FuelLow", DieselGeneratorAlarm.FuelLow),
            ("EmergencyStop", DieselGeneratorAlarm.EmergencyStop),
            ("StartTimeout", DieselGeneratorAlarm.StartTimeout),
            ("SyncTimeout", DieselGeneratorAlarm.SyncTimeout),
            ("Overload", DieselGeneratorAlarm.Overload),
            ("ReversePower", DieselGeneratorAlarm.ReversePower),
            ("GridLost", DieselGeneratorAlarm.GridLost)
        };

        public void RunCycle(IDieselGeneratorPointPort? port)
        {
            if (port == null)
                return;

            double start = ReadNumeric(port, StartCommandPoint);
            double stop = ReadNumeric(port, StopCommandPoint);
            bool hasCommand = Math.Abs(start) > 0.5 || Math.Abs(stop) > 0.5;
            if (hasCommand)
            {
                if (Math.Abs(stop - 1.0) < 0.5)
                    DeviceControlFacade.TryStopDieselGenerator(out _);
                else if (Math.Abs(start - 1.0) < 0.5)
                    DeviceControlFacade.TryStartDieselGenerator(out _);

                // 脉冲自动复位：无论命令被门面拒绝、幂等还是非 1 电平，都在同一周期归零。
                port.Write(StartCommandPoint, (ushort)0);
                port.Write(StopCommandPoint, (ushort)0);
            }

            var ess = SimulatorHost.Instance.TryGetEss();
            var snapshot = ess?.DieselGenerator?.GetSnapshot();
            if (snapshot == null)
                return;

            port.Write(StartStatusPoint, (ushort)(snapshot.StartCompleted ? 1 : 0));
            port.Write("RunState", (ushort)(int)snapshot.RunState);
            port.Write("BreakerClosed", (ushort)(snapshot.BreakerClosed ? 1 : 0));
            port.Write("GridAvailable", (ushort)(snapshot.GridAvailable ? 1 : 0));
            port.Write("ActivePowerKw", (float)snapshot.OutputActivePowerKw);
            port.Write("ReactivePowerKvar", (float)snapshot.OutputReactivePowerKvar);
            port.Write("ApparentPowerKva", (float)snapshot.ApparentPowerKva);
            port.Write("PowerFactor", (float)snapshot.PowerFactor);
            port.Write("OutputVoltageV", (float)snapshot.OutputVoltageV);
            port.Write("OutputFrequencyHz", (float)snapshot.GeneratorFrequencyHz);
            port.Write("PhaseAngleErrorDeg", (float)snapshot.PhaseAngleErrorDeg);
            port.Write("ActiveEnergyKwh", (float)snapshot.ActiveEnergyKwh);
            port.Write("RunningHours", (float)snapshot.RunningHours);
            port.Write("AlarmWord", (ushort)((int)snapshot.Alarms & 0xFFFF));
            foreach (var (name, alarm) in AlarmPoints)
                port.Write(name, (ushort)(snapshot.Alarms.HasFlag(alarm) ? 1 : 0));

            var loads = ess?.GetIslandLoadSnapshots() ?? Array.Empty<IslandLoadSnapshot>();
            int connected = 0;
            foreach (var load in loads)
                if (load.IsConnected) connected++;
            port.Write("IslandGridForming", (ushort)(snapshot.IslandGridForming ? 1 : 0));
            port.Write("IslandOverload", (ushort)(snapshot.IslandOverload ? 1 : 0));
            port.Write("IslandVoltageV", (float)snapshot.IslandVoltageV);
            port.Write("IslandFrequencyHz", (float)snapshot.IslandFrequencyHz);
            port.Write("IslandDemandActivePowerKw", (float)snapshot.IslandDemandActivePowerKw);
            port.Write("IslandServedActivePowerKw", (float)snapshot.IslandServedActivePowerKw);
            port.Write("IslandUnservedActivePowerKw", (float)snapshot.IslandUnservedActivePowerKw);
            port.Write("IslandLoadCount", (ushort)Math.Min(ushort.MaxValue, loads.Count));
            port.Write("IslandLoadConnectedCount", (ushort)Math.Min(ushort.MaxValue, connected));
            port.Write("IslandLoadShedCount", (ushort)Math.Min(ushort.MaxValue, loads.Count - connected));
            port.Write("IslandReconnectReady", (ushort)(snapshot.ReconnectReady ? 1 : 0));
            port.Write("IslandAvailableHeadroomKw",
                (float)Math.Max(0, snapshot.ActivePowerLimitKw - snapshot.IslandDemandActivePowerKw));
            port.Write("IslandLossElapsedSec", (float)snapshot.IslandLossElapsedSec);
            port.Write("GridRestoreElapsedSec", (float)snapshot.GridRestoreElapsedSec);
        }

        private static double ReadNumeric(IDieselGeneratorPointPort port, string name)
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

    /// <summary>周期刷新 simDg1 对应寄存器；仅当前工程配置了柴发时启动。</summary>
    public sealed class DieselGeneratorModbusHostedService : BackgroundService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(DieselGeneratorModbusHostedService));
        private readonly SimulatorConfig _cfg;
        private readonly DieselGeneratorModbusRuntime _runtime = new();

        public DieselGeneratorModbusHostedService(IOptions<SimulatorConfig> options)
        {
            _cfg = options.Value;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_cfg.DieselGenerator == null)
                return;

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var server = SimulatorHost.Instance.Get<ModbusSimServer>(DieselGeneratorModbusRuntime.ServerName);
                    if (server != null)
                        _runtime.RunCycle(new DieselGeneratorModbusPointPort(server));
                }
                catch (Exception ex)
                {
                    Log.Debug("柴发 Modbus 桥接周期异常", ex);
                }
            }
        }
    }
}
