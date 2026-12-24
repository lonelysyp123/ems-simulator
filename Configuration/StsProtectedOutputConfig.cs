namespace EssSimulator.Configuration
{
    /// <summary>STS 受保护输出母线上的静态三相负载。</summary>
    public sealed class StsOutputLoadConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "受保护负载";
        /// <summary>负荷消耗有功（非负，kW），与组态 load.activePowerKw 的符号相反。</summary>
        public double ActivePowerKw { get; set; }
        /// <summary>无功沿用 load.reactivePowerKvar 的符号约定，不取反。</summary>
        public double ReactivePowerKvar { get; set; }
    }

    /// <summary>STS 受保护输出母线上的光伏单元，沿用独立 PvUnitDevice 模型。</summary>
    public sealed class StsOutputPvConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "受保护母线光伏";
        public PvUnitRuntimeConfig Unit { get; set; } = new();
    }

    /// <summary>
    /// 挂在 STS 受保护输出母线上的储能 PCS 支路。它与一条 BMS 电池堆一一配对，
    /// 使用能量/SOC 聚合状态；并网时按自发自用吸收盈余 PV，离网时具备构网许可者可承担 V/f 平衡。
    /// </summary>
    public sealed class StsOutputStorageConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "受保护母线储能";
        public double RatedPowerKw { get; set; } = 1000;
        public double MaxPowerKw { get; set; } = 1100;
        public double RatedEnergyKwh { get; set; } = 1000;
        public double InitialSoc { get; set; } = 0.5;
        public double MinSoc { get; set; } = 0.1;
        public double MaxSoc { get; set; } = 0.95;
        public double Efficiency { get; set; } = 0.99;
        /// <summary>BMS 额定充放电倍率（1/h），充放电功率同时受 PCS 最大功率与 SOC 窗口约束。</summary>
        public double MaxChargeRate { get; set; } = 0.5;
        public double MaxChargePowerKw { get; set; } = 1000;
        public double MaxDischargePowerKw { get; set; } = 1000;
        /// <summary>是否允许在外部电源全部失电时转为构网电压源。</summary>
        public bool GridFormingEnabled { get; set; } = true;
    }

    /// <summary>
    /// STS 后面的真实受保护 AC 网络。STS 合闸时由所选输入承担净交换功率；
    /// 断开时由输出母线上可用的构网储能建压，并独立平衡本地 PV、储能和负载。
    /// </summary>
    public sealed class StsProtectedOutputNetworkConfig
    {
        public string BusId { get; set; } = "";
        public string Name { get; set; } = "受保护输出母线";
        public List<StsOutputLoadConfig> Loads { get; set; } = new();
        public List<StsOutputPvConfig> PvUnits { get; set; } = new();
        public List<StsOutputStorageConfig> Storages { get; set; } = new();
        /// <summary>允许受保护母线经合闸 STS 向输入侧反送有功/无功。</summary>
        public bool AllowReversePower { get; set; } = true;
        /// <summary>外部电源接通时，储能是否也按本地净功率自主充放（默认只在离网时平衡）。</summary>
        public bool AutoBalanceStorageInGridMode { get; set; } = true;
        /// <summary>输入侧恢复并完成合格确认后，自动将本地构网储能切回跟网并恢复外部供电。</summary>
        public bool AutoReconnectWhenInputRestored { get; set; } = true;
    }
}
