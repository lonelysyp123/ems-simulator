namespace EssSimulator.EssDeviceSimModel.Model
{
    /// <summary>径向运行时母线 Id，组态抽头与求解器共用。</summary>
    public static class RuntimeBusIds
    {
        public const string Grid = "BUS_GRID";
        public const string AfterMainBreaker = "BUS_AFTER_MAIN_BRK";
        public const string Station35 = "BUS_35";
        /// <summary>
        /// 第 <paramref name="sectionIndex"/> 段站用 35 kV 母线（0 基）。
        /// 单主变/单母线工程仍使用 <see cref="Station35"/>；多主变分列工程从第二段起为
        /// <c>BUS_35_S2</c>、<c>BUS_35_S3</c>…。
        /// </summary>
        public static string StationSection(int sectionIndex) =>
            sectionIndex <= 0 ? Station35 : $"BUS_35_S{sectionIndex + 1}";

        public static bool TryParseStationSection(string? busId, out int sectionIndex)
        {
            sectionIndex = 0;
            if (string.IsNullOrWhiteSpace(busId))
                return false;
            if (string.Equals(busId, Station35, StringComparison.Ordinal))
                return true;
            const string prefix = "BUS_35_S";
            if (!busId.StartsWith(prefix, StringComparison.Ordinal))
                return false;
            if (!int.TryParse(busId.AsSpan(prefix.Length), out int oneBased) || oneBased < 2)
                return false;
            sectionIndex = oneBased - 1;
            return true;
        }

        public static bool IsStationSection(string? busId) =>
            TryParseStationSection(busId, out _);
        /// <summary>
        /// 市电侧 35 kV 等值检测母线，仅用于 STS 的 A 区（市电侧）读数与功率归属中间汇总，
        /// 不参与主变/柴发一次接线变更；主断分闸时该母线视为失电。
        /// </summary>
        public const string Station35Mains = "BUS_35_MAINS";

        /// <summary>历史径向图 Id，等价于 <see cref="AfterMainBreaker"/>。</summary>
        public const string LegacyAfterMainBreaker = "BUS_MAIN_SEC";

        public static string Unit690(int unitIndex) => $"BUS_690_U{unitIndex}";
        public static string Unit690Left(int unitIndex) => Unit690Ear(unitIndex, 0, right: false);
        public static string Unit690Right(int unitIndex) => Unit690Ear(unitIndex, 0, right: true);

        /// <summary>
        /// 双耳箱变低压母线。第 0 台保持 <c>BUS_690_U{u}_L/R</c>；第 1 台为 <c>BUS_690_U{u}_T1_L/R</c>。
        /// </summary>
        public static string Unit690Ear(int unitIndex, int xfmrIndex, bool right)
        {
            string side = right ? "R" : "L";
            return xfmrIndex <= 0
                ? $"BUS_690_U{unitIndex}_{side}"
                : $"BUS_690_U{unitIndex}_T{xfmrIndex}_{side}";
        }

        /// <summary>把历史别名收成规范 Id；空或未知 Id 原样返回。</summary>
        public static string Canonicalize(string? busId)
        {
            if (string.IsNullOrWhiteSpace(busId))
                return busId ?? string.Empty;
            if (string.Equals(busId, LegacyAfterMainBreaker, StringComparison.Ordinal))
                return AfterMainBreaker;
            return busId;
        }

        public static bool TryParseUnit690(string busId, out int unitIndex)
        {
            unitIndex = -1;
            const string prefix = "BUS_690_U";
            if (string.IsNullOrWhiteSpace(busId) || !busId.StartsWith(prefix, StringComparison.Ordinal))
                return false;
            return int.TryParse(busId.AsSpan(prefix.Length), out unitIndex) && unitIndex >= 0;
        }

        public static bool TryParseUnit690Ear(string busId, out int unitIndex, out bool rightEar) =>
            TryParseUnit690Ear(busId, out unitIndex, out _, out rightEar);

        public static bool TryParseUnit690Ear(string busId, out int unitIndex, out int xfmrIndex, out bool rightEar)
        {
            unitIndex = -1;
            xfmrIndex = 0;
            rightEar = false;
            const string prefix = "BUS_690_U";
            if (string.IsNullOrWhiteSpace(busId) || !busId.StartsWith(prefix, StringComparison.Ordinal))
                return false;
            var rest = busId.AsSpan(prefix.Length);
            if (rest.EndsWith("_L", StringComparison.Ordinal))
                rightEar = false;
            else if (rest.EndsWith("_R", StringComparison.Ordinal))
                rightEar = true;
            else
                return false;

            var body = rest[..^2];
            int tAt = body.LastIndexOf("_T");
            if (tAt >= 0)
            {
                if (!int.TryParse(body[..tAt], out unitIndex) || unitIndex < 0)
                    return false;
                return int.TryParse(body[(tAt + 2)..], out xfmrIndex) && xfmrIndex >= 0;
            }

            xfmrIndex = 0;
            return int.TryParse(body, out unitIndex) && unitIndex >= 0;
        }
    }
}
