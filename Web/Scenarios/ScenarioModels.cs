using System;
using System.Collections.Generic;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>曲线上的一个关键点：场景开始后的秒数 → 数值。点间线性插值。</summary>
    public sealed class ScenarioCurvePoint
    {
        /// <summary>相对场景开始的秒数（≥0）。</summary>
        public double TimeSeconds { get; set; }

        public double Value { get; set; }
    }

    /// <summary>一条随相对时间变化的曲线。空曲线表示场景不驱动该量。</summary>
    public sealed class ScenarioCurve
    {
        public List<ScenarioCurvePoint> Points { get; set; } = new();
    }

    /// <summary>
    /// 场景复现定义：负载有功/无功、全站光伏辐照、环境温度四条曲线。
    /// 保存为 configs/scenarios/{id}.json，可创建多个，运行时下拉选择其一。
    /// </summary>
    public sealed class ScenarioDefinition
    {
        public int SchemaVersion { get; set; } = 1;

        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public string Description { get; set; } = "";

        /// <summary>默认播放倍速（场景秒 / 墙钟秒）。</summary>
        public double Speed { get; set; } = 1;

        /// <summary>负载有功（kW，≤0，负=消耗）。</summary>
        public ScenarioCurve LoadActiveKw { get; set; } = new();

        /// <summary>负载无功（kvar，可正可负）。</summary>
        public ScenarioCurve LoadReactiveKvar { get; set; } = new();

        /// <summary>全站光伏平面辐照（W/㎡，0~1000）。</summary>
        public ScenarioCurve IrradianceWm2 { get; set; } = new();

        /// <summary>环境温度（℃，-40~90）：同时作用于光伏方阵与储能舱/PCS。</summary>
        public ScenarioCurve TemperatureC { get; set; } = new();

        public DateTime CreatedAtUtc { get; set; }

        public DateTime UpdatedAtUtc { get; set; }
    }

    /// <summary>列表用的场景摘要（不含曲线明细）。</summary>
    public sealed class ScenarioSummary
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public double Speed { get; set; }
        public double DurationSeconds { get; set; }
        public int LoadActivePointCount { get; set; }
        public int LoadReactivePointCount { get; set; }
        public int IrradiancePointCount { get; set; }
        public int TemperaturePointCount { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
