namespace EssSimulator.EssDeviceSimModel.Sts
{
    /// <summary>
    /// STS 所在电压等级的判据档案。标称电压是线电压有效值；电压窗口用标幺值保存，
    /// 避免在四档电压各自复制一套计算逻辑。额定电流和容量属于单台 STS，不在这里。
    /// </summary>
    public sealed record StsVoltageProfile
    {
        public required string Id { get; init; }
        public required string DisplayName { get; init; }
        public required double NominalLineVoltageV { get; init; }
        public required double NominalFrequencyHz { get; init; }

        /// <summary>未合格源进入“合格”所需的电压下/上限（pu）。</summary>
        public required double QualifyVoltageMinPu { get; init; }
        public required double QualifyVoltageMaxPu { get; init; }

        /// <summary>已合格源保持合格的电压下/上限（pu），与投入窗口之间形成滞回。</summary>
        public required double DropoutVoltageMinPu { get; init; }
        public required double DropoutVoltageMaxPu { get; init; }

        public required double QualifyFrequencyMinHz { get; init; }
        public required double QualifyFrequencyMaxHz { get; init; }
        public required double DropoutFrequencyMinHz { get; init; }
        public required double DropoutFrequencyMaxHz { get; init; }

        /// <summary>进入合格态前的连续合格时间（仿真秒）。</summary>
        public required double QualifyConfirmSec { get; init; }
        /// <summary>已合格源连续越限多久后判失效（仿真秒）。</summary>
        public required double DropoutConfirmSec { get; init; }
        /// <summary>先断后合的最小开路保持时间（仿真秒）。</summary>
        public required double MinOpenIntervalSec { get; init; }

        public required IReadOnlyList<int> AllowedPoleCounts { get; init; }
        public required int DefaultPoleCount { get; init; }
        public bool SupportsNeutralSwitching { get; init; }

        public double QualifyVoltageMinV => NominalLineVoltageV * QualifyVoltageMinPu;
        public double QualifyVoltageMaxV => NominalLineVoltageV * QualifyVoltageMaxPu;
        public double DropoutVoltageMinV => NominalLineVoltageV * DropoutVoltageMinPu;
        public double DropoutVoltageMaxV => NominalLineVoltageV * DropoutVoltageMaxPu;
    }

    /// <summary>
    /// 四档内置电压档案。数值是仿真联调用的可修改默认值，不是所有现场设备的通用保护定值；
    /// 现场项目应按设备数据和并网/保护要求整定。每档单独给参数，不按电压倍率缩放。
    /// </summary>
    public static class StsVoltageProfileCatalog
    {
        public const string Lv380Id = "lv-380";
        public const string Lv690Id = "lv-690";
        public const string Mv10kId = "mv-10k";
        public const string Mv35kId = "mv-35k";

        private static readonly IReadOnlyDictionary<string, StsVoltageProfile> Profiles =
            new Dictionary<string, StsVoltageProfile>(StringComparer.OrdinalIgnoreCase)
            {
                [Lv380Id] = new()
                {
                    Id = Lv380Id,
                    DisplayName = "380 V 低压",
                    NominalLineVoltageV = 380,
                    NominalFrequencyHz = 50,
                    QualifyVoltageMinPu = 0.90,
                    QualifyVoltageMaxPu = 1.10,
                    DropoutVoltageMinPu = 0.85,
                    DropoutVoltageMaxPu = 1.15,
                    QualifyFrequencyMinHz = 47.5,
                    QualifyFrequencyMaxHz = 52.5,
                    DropoutFrequencyMinHz = 47.0,
                    DropoutFrequencyMaxHz = 53.0,
                    QualifyConfirmSec = 0.20,
                    DropoutConfirmSec = 0.05,
                    MinOpenIntervalSec = 0.02,
                    AllowedPoleCounts = new[] { 3, 4 },
                    DefaultPoleCount = 4,
                    SupportsNeutralSwitching = true
                },
                [Lv690Id] = new()
                {
                    Id = Lv690Id,
                    DisplayName = "690 V 低压",
                    NominalLineVoltageV = 690,
                    NominalFrequencyHz = 50,
                    QualifyVoltageMinPu = 0.90,
                    QualifyVoltageMaxPu = 1.10,
                    DropoutVoltageMinPu = 0.85,
                    DropoutVoltageMaxPu = 1.15,
                    QualifyFrequencyMinHz = 47.5,
                    QualifyFrequencyMaxHz = 52.5,
                    DropoutFrequencyMinHz = 47.0,
                    DropoutFrequencyMaxHz = 53.0,
                    QualifyConfirmSec = 0.30,
                    DropoutConfirmSec = 0.10,
                    MinOpenIntervalSec = 0.03,
                    AllowedPoleCounts = new[] { 3 },
                    DefaultPoleCount = 3,
                    SupportsNeutralSwitching = false
                },
                [Mv10kId] = new()
                {
                    Id = Mv10kId,
                    DisplayName = "10 kV 中压",
                    NominalLineVoltageV = 10000,
                    NominalFrequencyHz = 50,
                    QualifyVoltageMinPu = 0.90,
                    QualifyVoltageMaxPu = 1.10,
                    DropoutVoltageMinPu = 0.85,
                    DropoutVoltageMaxPu = 1.15,
                    QualifyFrequencyMinHz = 48.5,
                    QualifyFrequencyMaxHz = 51.5,
                    DropoutFrequencyMinHz = 47.5,
                    DropoutFrequencyMaxHz = 52.5,
                    QualifyConfirmSec = 0.50,
                    DropoutConfirmSec = 0.20,
                    MinOpenIntervalSec = 0.06,
                    AllowedPoleCounts = new[] { 3 },
                    DefaultPoleCount = 3,
                    SupportsNeutralSwitching = false
                },
                [Mv35kId] = new()
                {
                    Id = Mv35kId,
                    DisplayName = "35 kV 中压",
                    NominalLineVoltageV = 35000,
                    NominalFrequencyHz = 50,
                    QualifyVoltageMinPu = 0.90,
                    QualifyVoltageMaxPu = 1.10,
                    DropoutVoltageMinPu = 0.85,
                    DropoutVoltageMaxPu = 1.15,
                    QualifyFrequencyMinHz = 48.5,
                    QualifyFrequencyMaxHz = 51.5,
                    DropoutFrequencyMinHz = 47.5,
                    DropoutFrequencyMaxHz = 52.5,
                    QualifyConfirmSec = 0.80,
                    DropoutConfirmSec = 0.30,
                    MinOpenIntervalSec = 0.08,
                    AllowedPoleCounts = new[] { 3 },
                    DefaultPoleCount = 3,
                    SupportsNeutralSwitching = false
                }
            };

        public static IReadOnlyList<StsVoltageProfile> All { get; } =
            Profiles.Values.OrderBy(p => p.NominalLineVoltageV).ToArray();

        public static IReadOnlyList<string> SupportedIds { get; } = new[]
        {
            Lv380Id, Lv690Id, Mv10kId, Mv35kId
        };

        public static bool TryGet(string? id, out StsVoltageProfile profile)
        {
            if (!string.IsNullOrWhiteSpace(id) && Profiles.TryGetValue(id, out var found))
            {
                profile = found;
                return true;
            }

            profile = null!;
            return false;
        }

        public static StsVoltageProfile Get(string id)
        {
            if (TryGet(id, out var profile))
                return profile;

            throw new ArgumentException(
                $"未知 STS 电压档案「{id}」。支持：{string.Join(", ", SupportedIds)}",
                nameof(id));
        }
    }
}
