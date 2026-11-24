using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel
{
    /// <summary>
    /// 电芯 OCV 曲线运行期形态：由 <see cref="CellModelConfig"/> 的 OCV 点与充/放电偏移点
    /// 预编译为数组，插值规则与历史 <see cref="LiFePO4BatteryOCVModel"/> 完全一致。
    /// 一个模型在构建电池堆时只编译一次，供该堆内所有电芯共享。
    /// </summary>
    public sealed class CellOcvProfile
    {
        private readonly double[] _soc;
        private readonly double[] _voltage;
        private readonly double[] _chargeSoc;
        private readonly double[] _chargeOffset;
        private readonly double[] _dischargeSoc;
        private readonly double[] _dischargeOffset;
        private readonly double _referenceCRate;

        /// <summary>内置默认 LFP 314Ah 曲线；未配置电芯模型时兜底。</summary>
        public static CellOcvProfile Default { get; } = new(CellModelDefaults.CreateLfp314Ah());

        public CellOcvProfile(CellModelConfig model)
        {
            ArgumentNullException.ThrowIfNull(model);

            var points = (model.Ocv ?? new List<CellOcvPoint>())
                .Where(p => p is { Voltage: > 0 })
                .OrderBy(p => p.SocPercent)
                .ToList();
            if (points.Count < 2)
                throw new ArgumentException($"电芯模型 {model.Id} 的 OCV 至少需要 2 个点", nameof(model));

            _soc = points.Select(p => Math.Clamp(p.SocPercent / 100.0, 0, 1)).ToArray();
            _voltage = points.Select(p => p.Voltage).ToArray();
            _referenceCRate = model.ReferenceCRate > 0 ? model.ReferenceCRate : 2.0;

            (_chargeSoc, _chargeOffset) = BuildOffsets(model.ChargeOffset);
            (_dischargeSoc, _dischargeOffset) = BuildOffsets(model.DischargeOffset);
        }

        /// <summary>参考倍率 (C)，仅充电/放电偏移使用。</summary>
        public double ReferenceCRate => _referenceCRate;

        /// <summary>按 SOC（0~1）与倍率计算端电压的 OCV 部分（不含内阻压降）。</summary>
        public double GetVoltageFromSOC(double soc, double cRate, bool isCharging)
        {
            soc = Math.Clamp(soc, 0, 1);
            double ocv = Interpolate(_soc, _voltage, soc);
            if (cRate <= 0)
                return ocv;

            var offsetSoc = isCharging ? _chargeSoc : _dischargeSoc;
            var offsetValues = isCharging ? _chargeOffset : _dischargeOffset;
            if (offsetValues.Length == 0)
                return ocv;

            double maxOffset = Interpolate(offsetSoc, offsetValues, soc);
            double ratio = Math.Sqrt(Math.Min(cRate / _referenceCRate, 1.0));
            return ocv + maxOffset * ratio;
        }

        /// <summary>按电压反算 SOC（0~1）。</summary>
        public double GetSOCFromVoltage(double voltage, double cRate, bool isCharging)
        {
            if (cRate <= 0)
                return InterpolateInverse(voltage);

            // 与历史实现一致：对 V(SOC)=voltage 做二分查找。
            double lower = 0, upper = 1, current = 0.5;
            for (int i = 0; i < 100; i++)
            {
                double v = GetVoltageFromSOC(current, cRate, isCharging);
                if (Math.Abs(v - voltage) < 0.001)
                    return current;
                if (v < voltage) lower = current;
                else upper = current;
                current = (lower + upper) / 2;
            }
            return current;
        }

        private static (double[] Soc, double[] Offset) BuildOffsets(List<CellOcvOffsetPoint>? points)
        {
            var list = (points ?? new List<CellOcvOffsetPoint>())
                .Where(p => p != null && double.IsFinite(p.OffsetVoltage))
                .OrderBy(p => p.SocPercent)
                .ToList();
            return (
                list.Select(p => Math.Clamp(p.SocPercent / 100.0, 0, 1)).ToArray(),
                list.Select(p => p.OffsetVoltage).ToArray());
        }

        private double InterpolateInverse(double voltage)
        {
            if (!double.IsFinite(voltage) || voltage <= _voltage[0]) return _soc[0];
            if (voltage >= _voltage[^1]) return _soc[^1];

            for (int i = 1; i < _voltage.Length; i++)
            {
                if (voltage > _voltage[i]) continue;
                double span = _voltage[i] - _voltage[i - 1];
                if (Math.Abs(span) < 1e-12) return _soc[i];
                double ratio = (voltage - _voltage[i - 1]) / span;
                return _soc[i - 1] + ratio * (_soc[i] - _soc[i - 1]);
            }
            return _soc[^1];
        }

        private static double Interpolate(double[] xs, double[] ys, double x)
        {
            if (xs.Length == 0 || ys.Length == 0) return 0;
            if (x <= xs[0]) return ys[0];
            if (x >= xs[^1]) return ys[^1];

            int idx = Array.BinarySearch(xs, x);
            if (idx >= 0) return ys[idx];
            idx = ~idx;
            if (idx <= 0) return ys[0];
            if (idx >= xs.Length) return ys[^1];

            double span = xs[idx] - xs[idx - 1];
            if (Math.Abs(span) < 1e-12) return ys[idx];
            double ratio = (x - xs[idx - 1]) / span;
            return ys[idx - 1] + ratio * (ys[idx] - ys[idx - 1]);
        }
    }
}
