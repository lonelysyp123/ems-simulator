using System;
using System.Collections.Generic;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>
    /// 场景归一化与校验：裁剪名称，拒绝非有限数、时间乱序或重复、越界值。
    /// 曲线点保持录入顺序，不重排。校验失败返回错误列表（中文），接口层据此回 400。
    /// </summary>
    public static class ScenarioValidator
    {
        public const int MaxPointsPerCurve = 2000;
        public const int MaxNameLength = 100;
        public const int MaxDescriptionLength = 500;
        public const double MinSpeed = 0.1;
        public const double MaxSpeed = 3600;
        public const double MinIrradianceWm2 = 0;
        public const double MaxIrradianceWm2 = 1000;
        public const double MinTemperatureC = -40;
        public const double MaxTemperatureC = 90;

        /// <summary>就地归一化并校验；返回错误列表，空表示通过。</summary>
        public static List<string> NormalizeAndValidate(ScenarioDefinition scenario)
        {
            var errors = new List<string>();
            if (scenario == null)
            {
                errors.Add("场景内容为空");
                return errors;
            }

            scenario.Name = (scenario.Name ?? string.Empty).Trim();
            scenario.Description = (scenario.Description ?? string.Empty).Trim();
            scenario.Id = (scenario.Id ?? string.Empty).Trim();

            if (scenario.Name.Length == 0)
                errors.Add("场景名称不能为空");
            else if (scenario.Name.Length > MaxNameLength)
                errors.Add($"场景名称不能超过 {MaxNameLength} 个字符");

            if (scenario.Description.Length > MaxDescriptionLength)
                errors.Add($"场景说明不能超过 {MaxDescriptionLength} 个字符");

            if (!IsValidSpeed(scenario.Speed))
                errors.Add($"默认倍速须在 {MinSpeed}~{MaxSpeed} 之间");

            scenario.LoadActiveKw ??= new ScenarioCurve();
            scenario.LoadReactiveKvar ??= new ScenarioCurve();
            scenario.IrradianceWm2 ??= new ScenarioCurve();
            scenario.TemperatureC ??= new ScenarioCurve();

            ValidateCurve(scenario.LoadActiveKw, "负载有功", errors, v => v <= 0 ? null : "负载有功只能 ≤0（负值=消耗）");
            ValidateCurve(scenario.LoadReactiveKvar, "负载无功", errors, _ => null);
            ValidateCurve(scenario.IrradianceWm2, "光照", errors, v =>
                v < MinIrradianceWm2 || v > MaxIrradianceWm2
                    ? $"光照须在 {MinIrradianceWm2}~{MaxIrradianceWm2} W/㎡ 之间"
                    : null);
            ValidateCurve(scenario.TemperatureC, "温度", errors, v =>
                v < MinTemperatureC || v > MaxTemperatureC
                    ? $"温度须在 {MinTemperatureC}~{MaxTemperatureC} ℃ 之间"
                    : null);

            bool anyPoints = scenario.LoadActiveKw.Points.Count > 0
                             || scenario.LoadReactiveKvar.Points.Count > 0
                             || scenario.IrradianceWm2.Points.Count > 0
                             || scenario.TemperatureC.Points.Count > 0;
            if (!anyPoints)
                errors.Add("场景至少需要一条曲线");

            return errors;
        }

        public static bool IsValidSpeed(double speed) =>
            double.IsFinite(speed) && speed >= MinSpeed && speed <= MaxSpeed;

        private static void ValidateCurve(
            ScenarioCurve curve,
            string label,
            List<string> errors,
            Func<double, string?> rangeError)
        {
            if (curve.Points == null)
            {
                curve.Points = new List<ScenarioCurvePoint>();
                return;
            }

            if (curve.Points.Count > MaxPointsPerCurve)
            {
                errors.Add($"{label}曲线最多 {MaxPointsPerCurve} 个点");
                return;
            }

            for (int i = 0; i < curve.Points.Count; i++)
            {
                var p = curve.Points[i];
                if (p == null)
                {
                    errors.Add($"{label}曲线第 {i + 1} 个点为空");
                    return;
                }

                if (!double.IsFinite(p.TimeSeconds) || p.TimeSeconds < 0)
                {
                    errors.Add($"{label}曲线第 {i + 1} 个点的时间须为不小于 0 的有限数（秒）");
                    return;
                }

                if (!double.IsFinite(p.Value))
                {
                    errors.Add($"{label}曲线第 {i + 1} 个点的数值不是有限数");
                    return;
                }

                string? range = rangeError(p.Value);
                if (range != null)
                {
                    errors.Add($"{label}曲线第 {i + 1} 个点：{range}");
                    return;
                }
            }

            // 时间必须按录入顺序递增：乱序的场景在界面上表达不出"哪一段先发生"，
            // 也不该被悄悄重排（存盘结果要和用户录入的顺序一致），所以直接拒绝。
            for (int i = 1; i < curve.Points.Count; i++)
            {
                double prev = curve.Points[i - 1].TimeSeconds;
                double cur = curve.Points[i].TimeSeconds;
                if (cur < prev)
                {
                    errors.Add(
                        $"{label}曲线的时间没有按先后顺序排列：第 {i + 1} 个点（{FormatClock(cur)}）早于第 {i} 个点（{FormatClock(prev)}）");
                    return;
                }

                // 同一时刻两个点无法插值
                if (cur == prev)
                {
                    errors.Add($"{label}曲线在 {cur} s 处有重复的时间点");
                    return;
                }
            }
        }

        /// <summary>把秒数写成 时:分:秒（小时不封顶 24），用于报错文案里定位是哪个点。</summary>
        private static string FormatClock(double seconds)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
        }
    }
}
