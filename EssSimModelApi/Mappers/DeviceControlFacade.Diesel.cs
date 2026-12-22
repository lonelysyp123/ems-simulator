using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssSimModelApi.Mappers
{
    /// <summary>
    /// 并网柴发直控门面：与 Web 按钮、esscmd、场景脚本及 simDg1 脉冲桥接共用。
    /// 所有方法受 <see cref="ExternalControlGate"/> 约束；设备命令与联锁由柴发模型统一判断。
    /// </summary>
    public static partial class DeviceControlFacade
    {
        public static bool TryStartDieselGenerator(out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = dg.TryStart(out var detail);
                return (ok, detail);
            }, out message);

        public static bool TryStopDieselGenerator(out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = dg.TryStop(out var detail);
                return (ok, detail);
            }, out message);

        public static bool TryResetDieselGenerator(out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = dg.TryResetFault(out var detail);
                return (ok, detail);
            }, out message);

        /// <summary>紧急停机：立即分闸停机并锁存 EmergencyStop，须复位后重新启动。</summary>
        public static bool TryEmergencyStopDieselGenerator(out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = dg.TryEmergencyStop(out var detail);
                return (ok, detail);
            }, out message);

        /// <summary>孤岛带载且市电恢复/同期满足后，请求站级主断合闸回并；不自动启机。</summary>
        public static bool TryRequestDieselGridReconnect(out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = dg.TryRequestGridReconnect(out var detail);
                return (ok, detail);
            }, out message);

        /// <summary>注入单个柴发故障/告警位（按枚举名，忽略大小写）。</summary>
        public static bool TryInjectDieselFault(string faultName, out string message)
        {
            message = string.Empty;
            if (string.IsNullOrWhiteSpace(faultName)
                || !Enum.TryParse<DieselGeneratorAlarm>(faultName.Trim(), ignoreCase: true, out var alarm)
                || alarm == DieselGeneratorAlarm.None)
            {
                message = "未知柴发故障类型，请使用 DieselGeneratorAlarm 枚举名（如 LowOilPressure）";
                return false;
            }

            return RunDieselControl(dg =>
            {
                bool ok = dg.TryInjectFault(alarm, out var detail);
                return (ok, detail);
            }, out message);
        }

        public static bool TrySetDieselBreaker(bool closed, out string message) =>
            RunDieselControl(dg =>
            {
                bool ok = closed
                    ? dg.TryRequestBreakerClose(out var detail)
                    : dg.TryOpenBreaker(out detail);
                return (ok, detail);
            }, out message);

        public static bool TrySetDieselPower(
            double? activePowerKw,
            double? reactivePowerKvar,
            out string message)
        {
            message = string.Empty;
            if (activePowerKw == null && reactivePowerKvar == null)
            {
                message = "有功与无功至少提供一项";
                return false;
            }

            return RunDieselControl(dg =>
            {
                var snap = dg.GetSnapshot();
                bool ok = dg.TrySetPower(
                    activePowerKw ?? snap.RequestedActivePowerKw,
                    reactivePowerKvar ?? snap.RequestedReactivePowerKvar,
                    out var detail);
                return (ok, detail);
            }, out message);
        }

        private static bool RunDieselControl(
            Func<DieselGeneratorDevice, (bool Ok, string Detail)> action,
            out string message)
        {
            message = string.Empty;
            if (!ExternalControlGate.TryAllow(out message))
                return false;

            var dg = SimulatorHost.Instance.TryGetEss()?.DieselGenerator;
            if (dg == null)
            {
                message = "当前工程未配置柴发，或仿真尚未初始化完成";
                return false;
            }

            var (ok, detail) = action(dg);
            message = detail;
            if (ok)
                UiSnapshotNotifier.RequestImmediatePush();
            return ok;
        }
    }
}
