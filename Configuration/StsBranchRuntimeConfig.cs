using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Configuration
{
    /// <summary>
    /// 一条由站级集成层显式启用的 STS 受保护负载支路。A/B 输入引用径向网络已有母线；
    /// B 的 CanAcceptLoad 不在配置里写死，必须由 B 区控制器在运行时注册。
    /// </summary>
    public sealed class StsBranchRuntimeConfig
    {
        public string Id { get; set; } = "sts1";
        /// <summary>来源组态的 STS 节点 Id；端口接线工程由转换器写入，供主接线卡片与运行时支路对应。</summary>
        public string TopologyNodeId { get; set; } = "";
        public string SourceABusId { get; set; } = "";
        public string SourceBBusId { get; set; } = "";
        public double ProtectedLoadActivePowerKw { get; set; }
        public double ProtectedLoadReactivePowerKvar { get; set; }
        public StsDeviceConfig Device { get; set; } = new();
        /// <summary>非空表示该支路输出接真实受保护交流网络；为空保持旧版静态受保护负载行为。</summary>
        public StsProtectedOutputNetworkConfig? OutputNetwork { get; set; }
    }
}
