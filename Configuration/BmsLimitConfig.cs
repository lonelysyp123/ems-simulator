namespace EssSimulator.Configuration
{
    /// <summary>BMS 最大允许充放电限值的计算口径。</summary>
    public enum BmsLimitMode
    {
        /// <summary>历史口径：用带载端电压做电压降额与功率→电流换算（会受瞬时电流反馈影响）。</summary>
        LegacyLoadVoltage = 0,
        /// <summary>上一版稳定口径：用平衡开路电压做电压降额与功率→电流换算。</summary>
        EquilibriumOcv = 1,
        /// <summary>预测型 SOP：在 SOC/温度查表电流约束下，用候选电流预测端电压求解允许电流与功率。</summary>
        PredictiveSop = 2
    }

    /// <summary>BMS 上报功率点的口径：直流侧（电池端）或交流侧（兼容旧行为）。</summary>
    public enum BmsPowerBasis
    {
        Ac = 0,
        Dc = 1
    }

    /// <summary>限值的主导约束来源。</summary>
    public enum BmsLimitReason
    {
        Normal = 0,
        Soc = 1,
        Temperature = 2,
        Voltage = 3,
        Protection = 4,
        Unlinked = 5,
        Fault = 6
    }

    /// <summary>
    /// BMS 限值模型运行时配置（Simulator.Runtime.BmsLimit）。
    /// 预测型 SOP 使用现有电芯模型的 OCV、倍率偏移与内阻；脉冲/RC 极化后续再扩展。
    /// </summary>
    public sealed class BmsLimitConfig
    {
        public BmsLimitMode Mode { get; set; } = BmsLimitMode.PredictiveSop;

        /// <summary>功率点口径：推荐 Dc；Ac 仅兼容旧 EMS 直接把 BMS 功率当 PCS 交流有功上限的行为。</summary>
        public BmsPowerBasis PowerBasis { get; set; } = BmsPowerBasis.Dc;

        /// <summary>用于计算基准电流的倍率（I_base = 电芯额定容量 × 倍率 × 并联数）。</summary>
        public double DefaultMaxRate { get; set; } = 0.5;

        /// <summary>SOC 硬截止回滞（0~1）：例如 90% 禁充后需回落到 89.5% 以下才解除。</summary>
        public double SocHysteresis { get; set; } = 0.005;

        /// <summary>单体电压硬截止回滞（V）：例如 3.55 V 截止后需回落到 3.54 V 以下才解除。</summary>
        public double VoltageHysteresisV { get; set; } = 0.01;

        /// <summary>限值恢复（升高）速率上限（kW/s）；≤0 表示不限制恢复速率。降额方向立即生效。</summary>
        public double MaxRecoveryKwPerSec { get; set; } = 5;

        /// <summary>限值恢复（升高）速率上限（A/s）；≤0 表示不限制恢复速率。降额方向立即生效。</summary>
        public double MaxRecoveryAPerSec { get; set; } = 5;

        /// <summary>预测时向前看的时间（s）：0 表示按当前 SOC 稳态预测；预留用于后续脉冲 SOP。</summary>
        public double PredictionHorizonSec { get; set; }
    }

    /// <summary>运行时生效的 BMS 限值配置（由 Program 从 Simulator.Runtime.BmsLimit 绑定后覆盖默认值）。</summary>
    public static class BmsLimitRuntime
    {
        public static BmsLimitConfig Active { get; set; } = new();
    }
}
