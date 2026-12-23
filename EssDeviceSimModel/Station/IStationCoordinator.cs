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

    /// <summary>
    /// 设备被站级协调器授予“在已由他源建压的本地孤岛上跟网运行”的权限。
    /// 授权不是并网许可：设备仍须有本地母线电压/频率、在运行模式且有合法指令；撤销授权即停止功率跟随。
    /// </summary>
    public interface IStationAuthorizedGridFollower
    {
        void SetStationGridFollowerAuthorization(bool authorized);
    }
}
