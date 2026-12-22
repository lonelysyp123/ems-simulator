using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.EssSimModelApi.Mappers
{
    /// <summary>STS 本地面板/HTTP/命令门面；实际互斥与条件判断都在 StsDevice 内完成。</summary>
    public static partial class DeviceControlFacade
    {
        public static bool TryTransferSts(string branchId, string source, out string message)
        {
            message = string.Empty;
            string normalized = source?.Trim() ?? "";
            var target = string.Equals(normalized, "A", StringComparison.OrdinalIgnoreCase)
                ? StsSourceId.A
                : string.Equals(normalized, "B", StringComparison.OrdinalIgnoreCase)
                    ? StsSourceId.B
                    : StsSourceId.None;
            if (target == StsSourceId.None)
            {
                message = "STS 目标电源只能是 A 或 B";
                return false;
            }

            return RunStsControl(branchId, device => ToResult(device.RequestTransfer(target)), out message);
        }

        public static bool TryOpenSts(string branchId, out string message) =>
            RunStsControl(branchId, device => ToResult(device.Open()), out message);

        public static bool TryResetSts(string branchId, out string message) =>
            RunStsControl(branchId, device => ToResult(device.Reset()), out message);

        public static bool TryTripSts(string branchId, out string message) =>
            RunStsControl(branchId, device => ToResult(device.Trip()), out message);

        public static bool TrySetStsAutoTransfer(string branchId, bool enabled, out string message) =>
            RunStsControl(branchId, device => ToResult(device.SetAutoTransfer(enabled)), out message);

        public static bool TrySetStsAutoRetransfer(string branchId, bool enabled, out string message) =>
            RunStsControl(branchId, device => ToResult(device.SetAutoRetransfer(enabled)), out message);

        private static (bool Ok, string Detail) ToResult(StsCommandResult result) =>
            (result.Accepted, result.Message);

        private static bool RunStsControl(
            string branchId,
            Func<StsDevice, (bool Ok, string Detail)> action,
            out string message)
        {
            message = string.Empty;
            if (!ExternalControlGate.TryAllow(out message))
                return false;
            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null)
            {
                message = "仿真尚未初始化完成";
                return false;
            }
            if (string.IsNullOrWhiteSpace(branchId)
                || !ess.TryGetStsBranch(branchId, out var branch))
            {
                message = $"未配置 STS 支路：{branchId}";
                return false;
            }

            var (ok, detail) = action(branch.Device);
            message = detail;
            if (ok)
                UiSnapshotNotifier.RequestImmediatePush();
            return ok;
        }
    }
}
