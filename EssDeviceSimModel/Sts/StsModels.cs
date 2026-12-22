using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Sts
{
    public enum StsSourceId
    {
        None = 0,
        A = 1,
        B = 2
    }

    public enum StsRunState
    {
        Isolated = 0,
        OnA = 1,
        OnB = 2,
        LockedOut = 3
    }

    [Flags]
    public enum StsAlarm
    {
        None = 0,
        ActiveSourceLost = 1 << 0,
        EmergencyTrip = 1 << 1
    }

    public enum StsTransitionReason
    {
        None = 0,
        InitialSelection = 1,
        ManualTransfer = 2,
        AutomaticSourceLost = 3,
        AutomaticRetransfer = 4,
        CommandOpen = 5,
        EmergencyTrip = 6,
        Reset = 7,
        /// <summary>上游电源容量不足，自动退出当前电源并等待回到备用电源。</summary>
        AutomaticCapacityTransfer = 8
    }

    /// <summary>
    /// 单路电源的分区读数。CanAcceptLoad 是“现在允许把 STS 下游负载接上来”的许可，
    /// 不是用电压合格推导出来的，也不用于判断已经接通的电源是否继续带电。
    /// </summary>
    public readonly record struct StsSourceReading(
        bool IsEnergized,
        double LineVoltageV,
        double FrequencyHz,
        bool CanAcceptLoad);

    public sealed class StsSourceStatus
    {
        public StsSourceId Source { get; init; }
        public bool IsEnergized { get; init; }
        public double LineVoltageV { get; init; }
        public double FrequencyHz { get; init; }
        public bool CanAcceptLoad { get; init; }
        public bool IsQualified { get; init; }
        public double QualifyProgressSec { get; init; }
        public double DropoutProgressSec { get; init; }
    }

    public sealed class StsSnapshot
    {
        public string DeviceId { get; init; } = "";
        public string Name { get; init; } = "";
        public string VoltageProfileId { get; init; } = "";
        public double NominalLineVoltageV { get; init; }
        public int PoleCount { get; init; }
        public StsRunState RunState { get; init; }
        public StsSourceId ActiveSource { get; init; }
        public StsSourceId PreferredSource { get; init; }
        public StsSourceId PendingSource { get; init; }
        public bool AutoTransferEnabled { get; init; }
        public bool AutoRetransferEnabled { get; init; }
        public double AutoRetransferDelaySec { get; init; }
        public bool HoldOpen { get; init; }
        public StsSourceStatus SourceA { get; init; } = new() { Source = StsSourceId.A };
        public StsSourceStatus SourceB { get; init; } = new() { Source = StsSourceId.B };
        public bool IsOutputEnergized => ActiveSource != StsSourceId.None;
        public double OutputLineVoltageV { get; init; }
        public double OutputFrequencyHz { get; init; }
        public double OutputLineCurrentA { get; init; }
        public double OutputActivePowerKw { get; init; }
        public double OutputReactivePowerKvar { get; init; }
        public double InputActivePowerKw { get; init; }
        public double InputReactivePowerKvar { get; init; }
        public double LossKw { get; init; }
        public double RequestedLoadActivePowerKw { get; init; }
        public double RequestedLoadReactivePowerKvar { get; init; }
        public long TransferCount { get; init; }
        public DateTime? LastTransferSimTime { get; init; }
        public double? LastTransferElapsedSec { get; init; }
        public StsTransitionReason LastTransitionReason { get; init; }
        public StsAlarm Alarms { get; init; }

        /// <summary>仅供程序化计算使用，不作为 Web/协议字段输出。</summary>
        internal AcInternalQuantities OutputAc { get; init; } = new();
    }

    public readonly record struct StsCommandResult(bool Accepted, string Message);

    public readonly record struct StsPowerDraw(double ActivePowerKw, double ReactivePowerKvar);

    /// <summary>
    /// 一个控制周期内，受保护负载与导通损耗应归属到哪一路电源。
    /// 未接通时两路电源的 STS 取电都为零，负载记为未供电需求。
    /// </summary>
    public sealed class StsPowerAllocation
    {
        public StsPowerDraw SourceA { get; init; }
        public StsPowerDraw SourceB { get; init; }
        public StsPowerDraw Output { get; init; }
        public double LossKw { get; init; }
        public double UnservedActivePowerKw { get; init; }
        public double UnservedReactivePowerKvar { get; init; }
    }

    /// <summary>把设备快照转换为按电源计费的取电需求，供上游潮流/能量账本使用。</summary>
    public static class StsPowerFlowAllocator
    {
        public static StsPowerAllocation Allocate(StsSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (snapshot.ActiveSource == StsSourceId.A)
            {
                return new StsPowerAllocation
                {
                    SourceA = new(snapshot.InputActivePowerKw, snapshot.InputReactivePowerKvar),
                    Output = new(snapshot.OutputActivePowerKw, snapshot.OutputReactivePowerKvar),
                    LossKw = snapshot.LossKw
                };
            }

            if (snapshot.ActiveSource == StsSourceId.B)
            {
                return new StsPowerAllocation
                {
                    SourceB = new(snapshot.InputActivePowerKw, snapshot.InputReactivePowerKvar),
                    Output = new(snapshot.OutputActivePowerKw, snapshot.OutputReactivePowerKvar),
                    LossKw = snapshot.LossKw
                };
            }

            var requested = new StsPowerDraw(
                snapshot.RequestedLoadActivePowerKw,
                snapshot.RequestedLoadReactivePowerKvar);
            return new StsPowerAllocation
            {
                UnservedActivePowerKw = requested.ActivePowerKw,
                UnservedReactivePowerKvar = requested.ReactivePowerKvar
            };
        }
    }
}
