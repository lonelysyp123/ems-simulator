using System.Text.RegularExpressions;

namespace EssSimulator.Configuration
{
    /// <summary>
    /// 电芯模型：一种电芯产品（型号）的独立电气、OCV 与热参数。
    /// 每个模型保存在 <c>configs/cell-models/&lt;id&gt;.json</c>，由
    /// <c>configs/cell-models/default.json</c> 记录当前全局选择；
    /// 所有 BMS 电池堆在启动时按选中的模型构建，新增电芯产品只需新增一个 JSON。
    /// </summary>
    public sealed class CellModelConfig
    {
        public string SchemaVersion { get; set; } = "1.0";

        /// <summary>模型 Id（同时是文件名），只允许字母、数字、点、下划线、短横线。</summary>
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>体系：LFP / NMC / LTO 等，仅用于展示。</summary>
        public string Chemistry { get; set; } = "LFP";
        public string? Manufacturer { get; set; }
        public string? Description { get; set; }

        // ---- 电气特性 ----

        /// <summary>标称电压 (V)。</summary>
        public double NominalVoltage { get; set; } = 3.2;
        /// <summary>额定容量 (Ah)。</summary>
        public double NominalCapacityAh { get; set; } = 314;
        /// <summary>放电截止电压 (V)。</summary>
        public double MinVoltage { get; set; } = 2.5;
        /// <summary>充电截止电压 (V)。</summary>
        public double MaxVoltage { get; set; } = 3.65;
        /// <summary>电芯 DCIR 内阻 (Ω)，用于端电压压降与 I²R 热损耗。</summary>
        public double InternalResistanceOhm { get; set; } = 0.0002;
        /// <summary>倍率电压偏移曲线的参考倍率 (C)。</summary>
        public double ReferenceCRate { get; set; } = 2.0;

        // ---- 热特性 ----

        /// <summary>电芯质量 (kg)，一阶热模型的时间常数与质量相关。</summary>
        public double MassKg { get; set; } = 0.05;
        /// <summary>比热容 (J/(kg·K))。</summary>
        public double SpecificHeatJPerKgK { get; set; } = 900;
        /// <summary>25℃ 附近基准等效散热系数 (W/K)。</summary>
        public double ThermalCoolingWPerK { get; set; } = 0.5;
        /// <summary>热损耗系数：发热功率 = I²R × 该系数，默认 1（全部焦耳热进入电芯）。</summary>
        public double HeatGenerationScale { get; set; } = 1.0;
        /// <summary>散热系数开始衰减的节点温度 (℃)。</summary>
        public double CoolingFactorRefCelsius { get; set; } = 25;
        /// <summary>散热系数衰减到最低值的节点温度 (℃)。</summary>
        public double CoolingFactorMinAtCelsius { get; set; } = 55;
        /// <summary>高温时散热系数相对基准的最低比例 (0~1]。</summary>
        public double CoolingFactorMinFraction { get; set; } = 0.3;

        // ---- OCV-SOC 曲线 ----

        /// <summary>静置 OCV-SOC 曲线，SOC 用 0~100。</summary>
        public List<CellOcvPoint> Ocv { get; set; } = new();

        /// <summary>充电方向在参考倍率下的最大电压偏移 (V)，可选；为空按 0 处理。</summary>
        public List<CellOcvOffsetPoint> ChargeOffset { get; set; } = new();

        /// <summary>放电方向在参考倍率下的最大电压偏移 (V，通常为负)，可选。</summary>
        public List<CellOcvOffsetPoint> DischargeOffset { get; set; } = new();

        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>单芯标称能量 (Wh)，用于展示与 BMS 额定能量核算。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public double NominalEnergyWh => NominalVoltage * NominalCapacityAh;

        public CellModelConfig Clone() => new()
        {
            SchemaVersion = SchemaVersion,
            Id = Id,
            Name = Name,
            Chemistry = Chemistry,
            Manufacturer = Manufacturer,
            Description = Description,
            NominalVoltage = NominalVoltage,
            NominalCapacityAh = NominalCapacityAh,
            MinVoltage = MinVoltage,
            MaxVoltage = MaxVoltage,
            InternalResistanceOhm = InternalResistanceOhm,
            ReferenceCRate = ReferenceCRate,
            MassKg = MassKg,
            SpecificHeatJPerKgK = SpecificHeatJPerKgK,
            ThermalCoolingWPerK = ThermalCoolingWPerK,
            HeatGenerationScale = HeatGenerationScale,
            CoolingFactorRefCelsius = CoolingFactorRefCelsius,
            CoolingFactorMinAtCelsius = CoolingFactorMinAtCelsius,
            CoolingFactorMinFraction = CoolingFactorMinFraction,
            Ocv = (Ocv ?? new List<CellOcvPoint>())
                .Where(p => p != null)
                .Select(p => new CellOcvPoint { SocPercent = p.SocPercent, Voltage = p.Voltage })
                .ToList(),
            ChargeOffset = (ChargeOffset ?? new List<CellOcvOffsetPoint>())
                .Where(p => p != null)
                .Select(p => new CellOcvOffsetPoint { SocPercent = p.SocPercent, OffsetVoltage = p.OffsetVoltage })
                .ToList(),
            DischargeOffset = (DischargeOffset ?? new List<CellOcvOffsetPoint>())
                .Where(p => p != null)
                .Select(p => new CellOcvOffsetPoint { SocPercent = p.SocPercent, OffsetVoltage = p.OffsetVoltage })
                .ToList(),
            UpdatedAtUtc = UpdatedAtUtc
        };

        /// <summary>
        /// 规范化（排序/裁剪）并校验。返回错误列表，空表示通过；通过后可直接落盘。
        /// </summary>
        public List<string> NormalizeAndValidate()
        {
            var errors = new List<string>();

            Id = (Id ?? "").Trim();
            Name = (Name ?? "").Trim();
            Chemistry = string.IsNullOrWhiteSpace(Chemistry) ? "LFP" : Chemistry.Trim();
            Manufacturer = string.IsNullOrWhiteSpace(Manufacturer) ? null : Manufacturer.Trim();
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

            if (!Regex.IsMatch(Id, @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$"))
                errors.Add("模型 Id 只能包含字母、数字、点、下划线、短横线，且不超过 64 个字符");
            if (string.Equals(Id, "default", StringComparison.OrdinalIgnoreCase))
                errors.Add("模型 Id 不能为 default（该文件名保留给默认选择）");
            if (string.IsNullOrWhiteSpace(Name))
                errors.Add("名称不能为空");

            if (!IsFiniteInRange(NominalVoltage, 0.5, 5.0))
                errors.Add("标称电压须在 0.5~5.0 V");
            if (!IsFiniteInRange(NominalCapacityAh, 0, 10000) || NominalCapacityAh <= 0)
                errors.Add("额定容量须在 0~10000 Ah");
            if (!IsFiniteInRange(MinVoltage, 0.5, 5.0) || !IsFiniteInRange(MaxVoltage, 0.5, 5.0)
                || MinVoltage >= MaxVoltage)
            {
                errors.Add("电压窗口须满足 0.5 ≤ 最低电压 < 最高电压 ≤ 5.0 V");
            }
            else if (!(MinVoltage < NominalVoltage && NominalVoltage < MaxVoltage))
            {
                errors.Add("标称电压须落在最低电压与最高电压之间");
            }

            if (!IsFiniteInRange(InternalResistanceOhm, 0, 1))
                errors.Add("内阻须在 0~1 Ω");
            if (!IsFiniteInRange(ReferenceCRate, 0, 20) || ReferenceCRate <= 0)
                errors.Add("参考倍率须在 0~20 C");

            if (!IsFiniteInRange(MassKg, 0, 100) || MassKg <= 0)
                errors.Add("质量须在 0~100 kg");
            if (!IsFiniteInRange(SpecificHeatJPerKgK, 0, 10000) || SpecificHeatJPerKgK <= 0)
                errors.Add("比热容须在 0~10000 J/(kg·K)");
            if (!IsFiniteInRange(ThermalCoolingWPerK, 0, 1000) || ThermalCoolingWPerK <= 0)
                errors.Add("散热系数须在 0~1000 W/K");
            if (!IsFiniteInRange(HeatGenerationScale, 0, 100) || HeatGenerationScale <= 0)
                errors.Add("热损耗系数须在 0~100");
            if (!IsFiniteInRange(CoolingFactorMinFraction, 0, 1) || CoolingFactorMinFraction <= 0)
                errors.Add("高温散热比例须在 (0,1]");
            if (!IsFiniteInRange(CoolingFactorRefCelsius, -50, 100))
                errors.Add("散热基准温度须在 -50~100 ℃");
            if (!IsFiniteInRange(CoolingFactorMinAtCelsius, -50, 200))
                errors.Add("高温拐点温度须在 -50~200 ℃");
            if (CoolingFactorRefCelsius >= CoolingFactorMinAtCelsius)
                errors.Add("散热基准温度须低于高温拐点温度");

            Ocv = NormalizeOcv(Ocv, errors);
            ChargeOffset = NormalizeOffsets(ChargeOffset, errors, "充电偏移");
            DischargeOffset = NormalizeOffsets(DischargeOffset, errors, "放电偏移");

            if (Ocv.Count < 2)
                errors.Add("OCV 曲线至少需要 2 个点");
            else
            {
                if (Ocv[0].SocPercent > 0.001)
                    errors.Add("OCV 曲线必须包含 SOC=0 的点");
                if (Ocv[^1].SocPercent < 99.999)
                    errors.Add("OCV 曲线必须包含 SOC=100 的点");
            }

            UpdatedAtUtc = DateTime.UtcNow;
            return errors;
        }

        private static bool IsFiniteInRange(double value, double min, double max) =>
            double.IsFinite(value) && value >= min && value <= max;

        private static List<CellOcvPoint> NormalizeOcv(List<CellOcvPoint>? points, List<string> errors)
        {
            var list = (points ?? new List<CellOcvPoint>())
                .Where(p => p != null)
                .Select(p => new CellOcvPoint
                {
                    SocPercent = Math.Clamp(FiniteOrZero(p.SocPercent), 0, 100),
                    Voltage = p.Voltage
                })
                .OrderBy(p => p.SocPercent)
                .ToList();

            for (int i = 0; i < list.Count; i++)
            {
                if (!IsFiniteInRange(list[i].Voltage, 0.5, 5.0))
                    errors.Add($"OCV 第 {i + 1} 点电压须在 0.5~5.0 V");
                if (i > 0 && list[i].SocPercent - list[i - 1].SocPercent < 0.001)
                    errors.Add("OCV 存在重复 SOC 点");
            }
            return list;
        }

        private static List<CellOcvOffsetPoint> NormalizeOffsets(
            List<CellOcvOffsetPoint>? points, List<string> errors, string label)
        {
            var list = (points ?? new List<CellOcvOffsetPoint>())
                .Where(p => p != null)
                .Select(p => new CellOcvOffsetPoint
                {
                    SocPercent = Math.Clamp(FiniteOrZero(p.SocPercent), 0, 100),
                    OffsetVoltage = p.OffsetVoltage
                })
                .OrderBy(p => p.SocPercent)
                .ToList();

            for (int i = 0; i < list.Count; i++)
            {
                if (!double.IsFinite(list[i].OffsetVoltage) || Math.Abs(list[i].OffsetVoltage) > 2.0)
                    errors.Add($"{label} 第 {i + 1} 点偏移须在 -2~2 V");
                if (i > 0 && list[i].SocPercent - list[i - 1].SocPercent < 0.001)
                    errors.Add($"{label} 存在重复 SOC 点");
            }
            return list;
        }

        private static double FiniteOrZero(double value) => double.IsFinite(value) ? value : 0;
    }

    /// <summary>OCV 曲线上的一个点。</summary>
    public sealed class CellOcvPoint
    {
        /// <summary>SOC，0~100。</summary>
        public double SocPercent { get; set; }
        /// <summary>静置开路电压 (V)。</summary>
        public double Voltage { get; set; }
    }

    /// <summary>倍率电压偏移曲线上的一个点。</summary>
    public sealed class CellOcvOffsetPoint
    {
        /// <summary>SOC，0~100。</summary>
        public double SocPercent { get; set; }
        /// <summary>参考倍率下的最大电压偏移 (V)。</summary>
        public double OffsetVoltage { get; set; }
    }

    /// <summary>内置默认电芯模型：与历史 LFP 314Ah 参数完全一致，保证未配置时行为不变。</summary>
    public static class CellModelDefaults
    {
        public const string DefaultId = "lfp-314ah";

        public static CellModelConfig CreateLfp314Ah() => new()
        {
            Id = DefaultId,
            Name = "LFP 314Ah（默认）",
            Chemistry = "LFP",
            Manufacturer = null,
            Description = "内置默认 LFP 曲线：沿用历史 3.05~3.33 V OCV 与 ±0.45 V@2C 偏移。",
            NominalVoltage = 3.2,
            NominalCapacityAh = 314,
            MinVoltage = 2.5,
            MaxVoltage = 3.65,
            InternalResistanceOhm = 0.0002,
            ReferenceCRate = 2.0,
            MassKg = 0.05,
            SpecificHeatJPerKgK = 900,
            ThermalCoolingWPerK = 0.5,
            HeatGenerationScale = 1.0,
            CoolingFactorRefCelsius = 25,
            CoolingFactorMinAtCelsius = 55,
            CoolingFactorMinFraction = 0.3,
            Ocv = new List<CellOcvPoint>
            {
                new() { SocPercent = 0, Voltage = 3.050 },
                new() { SocPercent = 5, Voltage = 3.150 },
                new() { SocPercent = 10, Voltage = 3.200 },
                new() { SocPercent = 15, Voltage = 3.210 },
                new() { SocPercent = 20, Voltage = 3.220 },
                new() { SocPercent = 25, Voltage = 3.225 },
                new() { SocPercent = 30, Voltage = 3.230 },
                new() { SocPercent = 35, Voltage = 3.235 },
                new() { SocPercent = 40, Voltage = 3.240 },
                new() { SocPercent = 45, Voltage = 3.245 },
                new() { SocPercent = 50, Voltage = 3.250 },
                new() { SocPercent = 55, Voltage = 3.255 },
                new() { SocPercent = 60, Voltage = 3.260 },
                new() { SocPercent = 65, Voltage = 3.265 },
                new() { SocPercent = 70, Voltage = 3.270 },
                new() { SocPercent = 75, Voltage = 3.275 },
                new() { SocPercent = 80, Voltage = 3.280 },
                new() { SocPercent = 85, Voltage = 3.285 },
                new() { SocPercent = 90, Voltage = 3.295 },
                new() { SocPercent = 95, Voltage = 3.310 },
                new() { SocPercent = 100, Voltage = 3.330 }
            },
            ChargeOffset = new List<CellOcvOffsetPoint>
            {
                new() { SocPercent = 0, OffsetVoltage = 0.00 },
                new() { SocPercent = 20, OffsetVoltage = 0.15 },
                new() { SocPercent = 40, OffsetVoltage = 0.22 },
                new() { SocPercent = 60, OffsetVoltage = 0.26 },
                new() { SocPercent = 80, OffsetVoltage = 0.35 },
                new() { SocPercent = 100, OffsetVoltage = 0.45 }
            },
            DischargeOffset = new List<CellOcvOffsetPoint>
            {
                new() { SocPercent = 0, OffsetVoltage = 0.00 },
                new() { SocPercent = 20, OffsetVoltage = -0.15 },
                new() { SocPercent = 40, OffsetVoltage = -0.22 },
                new() { SocPercent = 60, OffsetVoltage = -0.26 },
                new() { SocPercent = 80, OffsetVoltage = -0.35 },
                new() { SocPercent = 100, OffsetVoltage = -0.45 }
            }
        };
    }
}
