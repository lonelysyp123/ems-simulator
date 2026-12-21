using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Devices;

namespace EssSimulator.EssSimModelApi.Mappers
{
    /// <summary>
    /// 并网柴发本地直控门面：与 Web 按钮、命令和场景脚本共用，不经过 EMS 点表。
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
