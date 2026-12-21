namespace EssSimulator.EssDeviceSimModel.Model
{
    /// <summary>柴发机组运行状态（首版仅并网，不含孤岛/构网状态）。</summary>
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
        Fault = 6
    }

    /// <summary>柴发告警位。过载/逆功率是当前命令的即时越限，其余为事件锁存。</summary>
    [Flags]
    public enum DieselGeneratorAlarm
    {
        None = 0,
        StartTimeout = 1 << 0,
        SyncTimeout = 1 << 1,
        Overload = 1 << 2,
        ReversePower = 1 << 3,
        GridLost = 1 << 4,
        EmergencyStop = 1 << 5
    }

    /// <summary>不可变状态快照，供 Web/日志/测试读取，避免暴露模型可变字段。</summary>
    public sealed class DieselGeneratorSnapshot
    {
        public string DeviceId { get; init; } = "dg1";
        public string Name { get; init; } = "";
        public DieselGeneratorRunState RunState { get; init; }
        public bool EngineRunning { get; init; }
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
        public double SyncQualifiedSec { get; init; }
        public DieselGeneratorAlarm Alarms { get; init; }
        public bool CloseRequested { get; init; }
    }
}
