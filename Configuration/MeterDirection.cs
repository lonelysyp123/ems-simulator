namespace EssSimulator.Configuration
{
    /// <summary>
    /// 电表计量方向：正向保持现场原有符号；反向等价于 CT 极性接反，
    /// 把电流、有功/无功功率、功率因数以及正/反向电能累计方向一起取反。
    /// 仅影响电表读数与累计，不改变电站实际潮流。
    /// </summary>
    public enum MeterDirection
    {
        /// <summary>正向（默认）。</summary>
        Forward = 0,

        /// <summary>反向：所有带符号读数乘 -1。</summary>
        Reverse = 1
    }

    public static class MeterDirectionExtensions
    {
        /// <summary>按方向取反；避免零值变成 -0。</summary>
        public static double Apply(this MeterDirection direction, double value) =>
            direction == MeterDirection.Reverse && value != 0 ? -value : value;

        /// <summary>按方向取反；避免零值变成 -0。</summary>
        public static float Apply(this MeterDirection direction, float value) =>
            direction == MeterDirection.Reverse && value != 0 ? -value : value;
    }
}
