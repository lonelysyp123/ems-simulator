namespace EssSimulator.EssDeviceSimModel.Sts
{
    public sealed class StsDeviceConfig
    {
        public string Name { get; set; } = "STS";
        public string VoltageProfileId { get; set; } = StsVoltageProfileCatalog.Lv690Id;
        public double RatedCurrentA { get; set; } = 1000;
        /// <summary>额定电流下的导通损耗（kW）；0 表示当前项目不计算损耗。</summary>
        public double RatedConductionLossKw { get; set; }
        /// <summary>0 表示使用电压档案的默认极数；否则必须在该档案允许的极数内。</summary>
        public int PoleCount { get; set; }
        public StsSourceId PreferredSource { get; set; } = StsSourceId.A;
        public bool AutoTransferEnabled { get; set; } = true;
        /// <summary>默认不自动回切；首选电源恢复后由手动命令或策略决定是否返回。</summary>
        public bool AutoRetransferEnabled { get; set; }
        public double AutoRetransferDelaySec { get; set; } = 30;

        public int ResolvePoleCount(StsVoltageProfile profile) =>
            PoleCount > 0 ? PoleCount : profile.DefaultPoleCount;

        public void Validate(StsVoltageProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);

            ValidateProfile(profile);
            if (!double.IsFinite(RatedCurrentA) || RatedCurrentA <= 0)
                throw new ArgumentOutOfRangeException(nameof(RatedCurrentA), "需要大于 0 的有限额定电流");
            if (!double.IsFinite(RatedConductionLossKw) || RatedConductionLossKw < 0)
                throw new ArgumentOutOfRangeException(nameof(RatedConductionLossKw), "导通损耗不能为负");
            if (!double.IsFinite(AutoRetransferDelaySec) || AutoRetransferDelaySec < 0)
                throw new ArgumentOutOfRangeException(nameof(AutoRetransferDelaySec), "自动回切延时不能为负");
            if (PreferredSource is not (StsSourceId.A or StsSourceId.B))
                throw new ArgumentException("首选电源只能是 A 或 B", nameof(PreferredSource));
            if (!profile.AllowedPoleCounts.Contains(ResolvePoleCount(profile)))
                throw new ArgumentException(
                    $"电压档案 {profile.Id} 不支持 {ResolvePoleCount(profile)} 极",
                    nameof(PoleCount));
            if (ResolvePoleCount(profile) == 4 && !profile.SupportsNeutralSwitching)
                throw new ArgumentException($"电压档案 {profile.Id} 不支持切 N 线", nameof(PoleCount));
        }

        private static void ValidateProfile(StsVoltageProfile profile)
        {
            static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
            static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;

            if (string.IsNullOrWhiteSpace(profile.Id))
                throw new ArgumentException("电压档案 Id 不能为空", nameof(profile));
            if (!PositiveFinite(profile.NominalLineVoltageV))
                throw new ArgumentException("标称线电压必须为正有限值", nameof(profile));
            if (!PositiveFinite(profile.NominalFrequencyHz))
                throw new ArgumentException("标称频率必须为正有限值", nameof(profile));
            if (!PositiveFinite(profile.DropoutVoltageMinPu)
                || !double.IsFinite(profile.QualifyVoltageMinPu)
                || !double.IsFinite(profile.QualifyVoltageMaxPu)
                || !PositiveFinite(profile.DropoutVoltageMaxPu)
                || profile.DropoutVoltageMinPu > profile.QualifyVoltageMinPu
                || profile.QualifyVoltageMinPu >= 1
                || profile.QualifyVoltageMaxPu <= 1
                || profile.QualifyVoltageMaxPu > profile.DropoutVoltageMaxPu)
                throw new ArgumentException("电压投入/退出窗口及滞回顺序无效", nameof(profile));
            if (!PositiveFinite(profile.DropoutFrequencyMinHz)
                || !double.IsFinite(profile.QualifyFrequencyMinHz)
                || !double.IsFinite(profile.QualifyFrequencyMaxHz)
                || !PositiveFinite(profile.DropoutFrequencyMaxHz)
                || profile.DropoutFrequencyMinHz > profile.QualifyFrequencyMinHz
                || profile.QualifyFrequencyMinHz >= profile.NominalFrequencyHz
                || profile.QualifyFrequencyMaxHz <= profile.NominalFrequencyHz
                || profile.QualifyFrequencyMaxHz > profile.DropoutFrequencyMaxHz)
                throw new ArgumentException("频率投入/退出窗口及滞回顺序无效", nameof(profile));
            if (!NonNegativeFinite(profile.QualifyConfirmSec)
                || !NonNegativeFinite(profile.DropoutConfirmSec)
                || !NonNegativeFinite(profile.MinOpenIntervalSec))
                throw new ArgumentException("确认时间与最小开路时间不能为负", nameof(profile));
            if (profile.AllowedPoleCounts == null || profile.AllowedPoleCounts.Count == 0
                || profile.AllowedPoleCounts.Any(p => p is not (3 or 4))
                || !profile.AllowedPoleCounts.Contains(profile.DefaultPoleCount))
                throw new ArgumentException("极数配置无效", nameof(profile));
            if (profile.SupportsNeutralSwitching && !profile.AllowedPoleCounts.Contains(4))
                throw new ArgumentException("支持切 N 的档案必须允许 4 极", nameof(profile));
        }
    }
}
