using System.Collections.Generic;
using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel.Model
{
    public sealed class PtConfig
    {
        public double PrimaryLineVoltageV { get; set; } = 220000;
        public double SecondaryLineVoltageV { get; set; } = 100;
        public ThreePhaseConnection Connection { get; set; } = ThreePhaseConnection.Star;

        public double Ratio => SecondaryLineVoltageV > 1e-9
            ? PrimaryLineVoltageV / SecondaryLineVoltageV
            : 0;
    }

    public sealed class CtConfig
    {
        public double PrimaryCurrentA { get; set; } = 2000;
        public double SecondaryCurrentA { get; set; } = 5;

        public double Ratio => SecondaryCurrentA > 1e-9
            ? PrimaryCurrentA / SecondaryCurrentA
            : 0;
    }

    public sealed class MeterInstanceConfig
    {
        /// <summary>组态电表节点 Id；appsettings 默认/旧配置可为空。</summary>
        public string? NodeId { get; set; }
        /// <summary>运行时电表序号（1 基），对应 simMeter{Index} 与 meter{Index} 镜像。</summary>
        public int Index { get; set; }
        /// <summary>显示名（组态电表节点名称）。</summary>
        public string? Name { get; set; }
        public string? MountDescription { get; set; }
        public PtConfig Pt { get; set; } = new();
        public CtConfig Ct { get; set; } = new();
        public MeterReportedQuantity ReportedQuantity { get; set; } = MeterReportedQuantity.Primary;
        /// <summary>
        /// 计量方向：反向时电流、有功/无功、功率因数及正/反向电能累计均乘 -1。
        /// 默认正向，兼容既有 appsettings 与组态工程。
        /// </summary>
        public MeterDirection Direction { get; set; } = MeterDirection.Forward;
        public double BurdenVa { get; set; } = 5;
        public string AccuracyClass { get; set; } = "0.2S";
        /// <summary>
        /// 组态连线解析出的运行时母线 Id（如 BUS_AFTER_MAIN_BRK）。
        /// 空则按默认并网点抽头（主断下游）。
        /// </summary>
        public string? SourceBusId { get; set; }
        /// <summary>组态中连接的 AC 母线节点 Id（仅诊断/展示用）。</summary>
        public string? SourceTopologyBusId { get; set; }
    }

    public sealed class MeterConfig
    {
        public const string Section = "Meter";

        public MeterInstanceConfig PccMeter { get; set; } = new();

        /// <summary>
        /// 组态中的全部三相电表（只读测量设备，互不绑定）。
        /// 与 PccMeter 独立：PccMeter 由并网点位置自动推导或 appsettings 默认提供。
        /// </summary>
        public List<MeterInstanceConfig> Meters { get; set; } = new();
    }
}
