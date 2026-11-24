namespace EssSimulator.EssDeviceSimModel
{
    /// <summary>
    /// 历史 LFP OCV API 兼容入口。实际曲线由 <see cref="CellOcvProfile"/> 提供：
    /// 未选择电芯模型时使用内置默认 LFP 314Ah，行为与改造前一致。
    /// 新代码应直接通过 <see cref="CellOcvProfile"/> / 电芯模型调用。
    /// </summary>
    public class LiFePO4BatteryOCVModel
    {
        /// <inheritdoc cref="CellOcvProfile.GetVoltageFromSOC"/>
        public static double GetVoltageFromSOC(double soc, double cRate, bool isCharging) =>
            CellOcvProfile.Default.GetVoltageFromSOC(soc, cRate, isCharging);

        /// <inheritdoc cref="CellOcvProfile.GetSOCFromVoltage"/>
        public static double GetSOCFromVoltage(double voltage, double cRate, bool isCharging) =>
            CellOcvProfile.Default.GetSOCFromVoltage(voltage, cRate, isCharging);
    }
}
