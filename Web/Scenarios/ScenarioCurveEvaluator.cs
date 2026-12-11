using System;
using System.Collections.Generic;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>
    /// 曲线求值：点间线性插值，首点之前取首值、末点之后取末值（播完停在末值）。
    /// 入参须已通过 <see cref="ScenarioValidator.NormalizeAndValidate"/>（按时间升序、无重复）。
    /// </summary>
    public static class ScenarioCurveEvaluator
    {
        /// <summary>空曲线返回 null，表示场景不驱动该量。</summary>
        public static double? Evaluate(IReadOnlyList<ScenarioCurvePoint>? points, double timeSeconds)
        {
            if (points == null || points.Count == 0)
                return null;

            var first = points[0];
            if (points.Count == 1 || timeSeconds <= first.TimeSeconds)
                return first.Value;

            var last = points[points.Count - 1];
            if (timeSeconds >= last.TimeSeconds)
                return last.Value;

            // 二分找 timeSeconds 所在的区间 [lo, hi]
            int lo = 0;
            int hi = points.Count - 1;
            while (hi - lo > 1)
            {
                int mid = lo + (hi - lo) / 2;
                if (points[mid].TimeSeconds <= timeSeconds)
                    lo = mid;
                else
                    hi = mid;
            }

            var a = points[lo];
            var b = points[hi];
            double span = b.TimeSeconds - a.TimeSeconds;
            if (span <= 0)
                return b.Value;

            double k = (timeSeconds - a.TimeSeconds) / span;
            return a.Value + (b.Value - a.Value) * k;
        }

        /// <summary>曲线时长（末点时间，秒）；空曲线为 0。</summary>
        public static double DurationSeconds(IReadOnlyList<ScenarioCurvePoint>? points) =>
            points is { Count: > 0 } ? Math.Max(0, points[points.Count - 1].TimeSeconds) : 0;

        /// <summary>场景总时长：各曲线末点时间的最大值。</summary>
        public static double DurationSeconds(ScenarioDefinition scenario)
        {
            if (scenario == null)
                return 0;

            return Math.Max(
                Math.Max(DurationSeconds(scenario.LoadActiveKw?.Points), DurationSeconds(scenario.LoadReactiveKvar?.Points)),
                Math.Max(DurationSeconds(scenario.IrradianceWm2?.Points), DurationSeconds(scenario.TemperatureC?.Points)));
        }
    }
}
