namespace EssSimulator.EssDeviceSimModel.Model
{
    /// <summary>柴发机组运行状态（并网 PQ 与可选孤岛 V/f）。</summary>
    public enum DieselGeneratorRunState
    {
        Stopped = 0,
        Starting = 1,
        /// <summary>发动机已运行、机组建压建频完成，等待满足条件后合出口断路器。</summary>
        Ready = 2,
        /// <summary>出口断路器合闸，作为 PQ 注入并网发电。</summary>
        Connected = 3,
        /// <summary>正常停机：并网减载中，减到零后分闸。</summary>
        Unloading = 4,
        /// <summary>出口断路器已分、发动机仍在冷却运行。</summary>
        Cooling = 5,
        /// <summary>保护/异常跳闸锁存，需复位。</summary>
        Fault = 6,
        /// <summary>主断已隔离失电母线，柴发按斜坡建立孤岛电压/频率，出口断路器尚未合。</summary>
        IslandForming = 7,
        /// <summary>出口断路器已合，维持孤岛母线并带可投入负荷。</summary>
        Islanded = 8
    }

    /// <summary>
    /// 柴发告警/故障位（16 位，可直接写入 AlarmWord）。
    /// Overload/ReversePower 为当前命令越限；FuelLow/SyncTimeout 为告警；其余为故障锁存。
    /// </summary>
    [Flags]
    public enum DieselGeneratorAlarm
    {
        None = 0,
        StartTimeout = 1 << 0,
        SyncTimeout = 1 << 1,
        Overload = 1 << 2,
        ReversePower = 1 << 3,
        GridLost = 1 << 4,
        EmergencyStop = 1 << 5,
        LowOilPressure = 1 << 6,
        HighCoolantTemp = 1 << 7,
        OverSpeed = 1 << 8,
        OverVoltage = 1 << 9,
        UnderVoltage = 1 << 10,
        OverFrequency = 1 << 11,
        UnderFrequency = 1 << 12,
        OverCurrent = 1 << 13,
        BreakerFailure = 1 << 14,
        FuelLow = 1 << 15
    }

    /// <summary>不可变状态快照，供 Web/日志/测试读取，避免暴露模型可变字段。</summary>
    public sealed class DieselGeneratorSnapshot
    {
        public string DeviceId { get; init; } = "dg1";
        public string Name { get; init; } = "";
        public DieselGeneratorRunState RunState { get; init; }
        public bool EngineRunning { get; init; }
        /// <summary>启动完成反馈：Ready/并网/减载/冷却期间为 1；起动中、停机、故障为 0。</summary>
        public bool StartCompleted { get; init; }
        public bool EmergencyStopActive { get; init; }
        public bool EnableIslandMode { get; init; }
        public bool IslandGridForming { get; init; }
        public bool IslandOverload { get; init; }
        public double IslandVoltageV { get; init; }
        public double IslandFrequencyHz { get; init; }
        public double IslandLossElapsedSec { get; init; }
        public double IslandBuildQualifiedSec { get; init; }
        public double IslandLoadPickupDelaySec { get; init; }
        public double IslandLoadPickupIntervalSec { get; init; }
        public double GridRestoreElapsedSec { get; init; }
        public bool ReconnectReady { get; init; }
        public double IslandDemandActivePowerKw { get; init; }
        public double IslandDemandReactivePowerKvar { get; init; }
        public double IslandServedActivePowerKw { get; init; }
        public double IslandUnservedActivePowerKw { get; init; }
        public bool OtherGridFormingPresent { get; init; }
        public bool BreakerClosed { get; init; }
        public bool GridAvailable { get; init; }
        public double OutputActivePowerKw { get; init; }
        public double OutputReactivePowerKvar { get; init; }
        public double ActivePowerCommandKw { get; init; }
        public double ReactivePowerCommandKvar { get; init; }
        public double RequestedActivePowerKw { get; init; }
        public double RequestedReactivePowerKvar { get; init; }
        public double RatedPowerKw { get; init; }
        public double RatedApparentPowerKva { get; init; }
        public double ActivePowerLimitKw { get; init; }
        public double ApparentPowerKva { get; init; }
        public double PowerFactor { get; init; }
        public double OutputVoltageV { get; init; }
        public double GeneratorFrequencyHz { get; init; }
        public double GridPhaseAngleDeg { get; init; }
        public double RotorPhaseAngleDeg { get; init; }
        public double PhaseAngleErrorDeg { get; init; }
        public double ActiveEnergyKwh { get; init; }
        public double RunningHours { get; init; }
        public double SyncQualifiedSec { get; init; }
        public DieselGeneratorAlarm Alarms { get; init; }
        public bool CloseRequested { get; init; }
    }
}
