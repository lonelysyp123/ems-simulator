using EssSimulator.EssDeviceSimModel.Propagation;

namespace EssSimulator.EssDeviceSimModel.Station
{
    /// <summary>
    /// 站级协调策略边界。设备模型只维护本地物理/控制规律；源容量许可、负荷投切顺序、
    /// 并网/孤岛切换、回并请求和其他跨设备策略由它实现。可通过 EnergyStorageSystem 构造注入替换。
    /// </summary>
    public interface IStationCoordinator
    {
        void OnStsBranchAttached(StsProtectedLoadBranch branch);
        bool IsStsSourceBAccepted(string branchId);
        void RegisterStsSourceBAcceptance(string branchId, Func<bool>? acceptance);
        void Step(DateTime simulationTime, TimeSpan elapsed);
    }
}
