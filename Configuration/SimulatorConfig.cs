using System.Collections.Generic;
using System.Linq;

namespace EssSimulator.Configuration
{
    public class RuntimeConfig
    {
        /// <summary>
        /// 积分步长倍数（无量纲）：仅放大 SOC、电能等积分量的 dt（基于真实回调间隔），不改变瞬时值动力学 dt。
        /// </summary>
        public double IntegrationStepMultiplier { get; set; } = 1.0;

        /// <summary>PCS 功率爬坡参数</summary>
        public PcsRampConfig PcsRamp { get; set; } = new();

        /// <summary>协议与仿真就绪后，向各 PCS 启停线圈写入 1 并驱动并网（默认合闸工况）。</summary>
        public bool AutoStartPcsOnStartup { get; set; } = true;

        /// <summary>电压源（电网）激活性传播周期（ms）。</summary>
        public int PropagationIntervalMs { get; set; } = 100;

        /// <summary>
        /// 单个仿真周期允许的最大墙钟间隔（s）。进程挂起、系统睡眠或系统时钟校正会让两拍之间
        /// 突然差出数十分钟，按此值截断，避免一步把几小时的损耗/制冷量灌进物理模型。
        /// ≤0 表示不截断（仅排障用）。
        /// </summary>
        public double MaxCycleElapsedSeconds { get; set; } = 5;

        /// <summary>设备 Step 后 Q-U 与电压传播的最大迭代轮数（≥1，首轮为 Phase3–5 主路径）。</summary>
        public int PropagationQuvMaxIterations { get; set; } = 3;

        /// <summary>Q-U/V 迭代相对电压收敛阈值（pu，相对 PCC 额定线电压）。</summary>
        public double PropagationVoltageTolerancePu { get; set; } = 0.001;

        /// <summary>电站热网络 / 气候（阶段 2：外温 + BMS 柜体空气）。</summary>
        public ThermalRuntimeConfig Thermal { get; set; } = new();

        /// <summary>BMS 最大允许充放电限值模型（Legacy / EquilibriumOcv / PredictiveSop）。</summary>
        public EssSimulator.Configuration.BmsLimitConfig BmsLimit { get; set; } = new();
    }

    /// <summary>热仿真运行时配置（Simulator.Runtime.Thermal）。</summary>
    public class ThermalRuntimeConfig
    {
        /// <summary>为 false 时 BMS 环境温回退到 <see cref="ClimateConfig.FixedCelsius"/>（默认 25）。</summary>
        public bool Enabled { get; set; } = true;

        public ClimateConfig Climate { get; set; } = new();
        public BmsCabinetThermalConfig Cabinet { get; set; } = new();

        /// <summary>多点温度探针偏置（°C）；挂点见 <see cref="ThermalProbeBiasesConfig"/>。</summary>
        public ThermalProbeBiasesConfig ProbeBiases { get; set; } = new();

        /// <summary>温度反馈：降额与寿命加速（阶段 5）。</summary>
        public ThermalFeedbackConfig Feedback { get; set; } = new();
    }

    /// <summary>电–热反馈：高温降额、温度加速日历老化。</summary>
    public class ThermalFeedbackConfig
    {
        public bool DeratingEnabled { get; set; } = true;

        /// <summary>开始线性降额的温度（°C）。</summary>
        public double DerateStartCelsius { get; set; } = 40;

        /// <summary>降额至下限的温度（°C）。</summary>
        public double DerateFullCelsius { get; set; } = 55;

        /// <summary>满降额时仍保留的功率比例（0–1）。</summary>
        public double MinPowerFactor { get; set; } = 0.2;

        public bool TemperatureAgingEnabled { get; set; } = true;

        public double AgingReferenceCelsius { get; set; } = 25;

        /// <summary>Arrhenius 系数 B≈Ea/R（K）；约 5000 时 45°C 相对 25°C 加速约 2–3 倍。</summary>
        public double AgingArrheniusB { get; set; } = 5000;

        /// <summary>参考温度下日历老化速率（每年 Age 增量，0–1）。</summary>
        public double CalendarAgingPerYearAtRef { get; set; } = 0.02;
    }

    /// <summary>各测点相对混合温度的固定偏置（模拟传感器安装位置误差）。</summary>
    public class ThermalProbeBiasesConfig
    {
        public double CabinetAirCelsius { get; set; }
        public double CoilCelsius { get; set; } = -1.5;
        public double CondenserCelsius { get; set; } = 2.0;
        public double LiquidSupplyCelsius { get; set; } = -2.0;
        public double LiquidReturnCelsius { get; set; } = 1.0;
        public double DehumidifierTopCelsius { get; set; } = 0.8;
        public double DehumidifierMidCelsius { get; set; }
        public double DehumidifierBottomCelsius { get; set; } = -0.8;
    }

    /// <summary>室外气温模型参数。</summary>
    public class ClimateConfig
    {
        /// <summary>若有值则忽略日变化，始终返回该温度（°C）。</summary>
        public double? FixedCelsius { get; set; }

        public double MinCelsius { get; set; } = 15;
        public double MaxCelsius { get; set; } = 35;

        /// <summary>日最高温出现的小时（0–24，可小数）。</summary>
        public double PeakHour { get; set; } = 14;
    }

    /// <summary>单个 BMS 柜体集总热网络参数。</summary>
    public class BmsCabinetThermalConfig
    {
        public double AirThermalCapacityJPerK { get; set; } = 80_000;
        public double ShellThermalCapacityJPerK { get; set; } = 200_000;
        public double BatteryThermalCapacityJPerK { get; set; } = 800_000;

        /// <summary>室外→外壳热阻（K/W）。</summary>
        public double OutdoorToShellResistanceKPerW { get; set; } = 0.04;

        /// <summary>外壳→柜内空气热阻（K/W）。</summary>
        public double ShellToAirResistanceKPerW { get; set; } = 0.015;

        /// <summary>电池等效热容节点→柜内空气热阻（K/W）。越小电池越易被柜内冷空气带走热量。</summary>
        public double BatteryToAirResistanceKPerW { get; set; } = 0.005;

        /// <summary>空调制冷功率（W）；0 表示无空调。</summary>
        public double HvacCoolingPowerW { get; set; } = 15000;

        /// <summary>空调目标柜温（°C）。</summary>
        public double HvacSetpointCelsius { get; set; } = 20;

        /// <summary>运行时是否允许空调工作（仍需 HvacCoolingPowerW&gt;0）。</summary>
        public bool HvacEnabled { get; set; } = true;

        /// <summary>制冷回差（°C）：高于设定+回差开启，低于设定关闭。</summary>
        public double HvacHysteresisCelsius { get; set; } = 2;

        /// <summary>比例制冷增益（W/°C），与额定功率取小。</summary>
        public double HvacProportionalGainWPerK { get; set; } = 2500;

        /// <summary>热网络节点温度下限（°C）：数值兜底，防止异常步长/参数把柜温拉到远低于环境。</summary>
        public double MinTemperatureCelsius { get; set; } = -40;

        /// <summary>热网络节点温度上限（°C）：数值兜底。</summary>
        public double MaxTemperatureCelsius { get; set; } = 125;
    }

    public class PcsRampConfig
    {
        /// <summary>功率变化斜率（默认与历史行为一致）</summary>
        public double Slope { get; set; } = 1;

        /// <summary>每一级功率变化时间间隔（ms）</summary>
        public int IntervalMs { get; set; } = 100;

        /// <summary>新设定值生效前初始延时（ms）</summary>
        public int DelayMs { get; set; } = 0;
    }

    public class ProtocolConfig
    {
        /// <summary>BMS Modbus TCP 基础端口（后续按步长递增）</summary>
        public int BaseBmsModbusPort { get; set; } = 1502;

        /// <summary>BMS 端口步长</summary>
        public int BmsPortStep { get; set; } = 10;

        /// <summary>EMU Modbus TCP 基础端口（每台 PCS 一个从站；与 appsettings 默认 1601 对齐以免与 BMS 1502 冲突）</summary>
        public int BaseEmuModbusPort { get; set; } = 1601;

        /// <summary>EMU 端口步长（单位：端口号）</summary>
        public int EmuPortStep { get; set; } = 1;

        /// <summary>EMU IEC 61850 MMS 基础端口（避开需特权的 102）。</summary>
        public int BaseEmuIec61850Port { get; set; } = 8102;

        /// <summary>EMU IEC 61850 端口步长。</summary>
        public int EmuIec61850PortStep { get; set; } = 1;

        /// <summary>
        /// GOOSE 网卡名。空=按 OS 默认（macOS en0 / Windows 0）；<c>none</c> 不收二层 GOOSE。
        /// </summary>
        public string? EmuIec61850GooseInterface { get; set; }

        /// <summary>是否订阅入向 GOOSE（外部 IED 遥控 yk/yt）。</summary>
        public bool EmuIec61850GooseSubscribe { get; set; } = true;

        /// <summary>入向 GOOSE AppID 基数，PCS N 使用 base+N（默认 0x2000）。</summary>
        public int EmuIec61850GooseSubscribeAppIdBase { get; set; } = 0x2000;

        /// <summary>
        /// 入向 GoCbRef。空=按台使用 <c>EMS_PCSxxPCS/LLN0$GO$GoCB1</c>（与 ems_goose.icd 一致）。
        /// 勿依赖「仅 AppID」：macOS 上空 GoCbRef/observer 路径不稳定。
        /// </summary>
        public string? EmuIec61850GooseSubscribeGoCbRef { get; set; }

        /// <summary>电表 Modbus TCP 端口</summary>
        public int EmModbusPort { get; set; } = 1500;

        /// <summary>是否启用 LocalControl 聚合协议（每个储能单元一路 simLc）。</summary>
        public bool EnableLocalControl { get; set; } = false;

        /// <summary>LocalControl Modbus TCP 基础端口。</summary>
        public int BaseLocalControlModbusPort { get; set; } = 1700;

        /// <summary>LocalControl 端口步长（单位：端口号）。</summary>
        public int LocalControlPortStep { get; set; } = 1;

        /// <summary>每路 LocalControl 聚合的 EMU 数（已废弃：simLc 按储能单元 1:1 创建）。</summary>
        public int LocalControlEmuPerGroup { get; set; } = 4;

        /// <summary>光伏 Logger Modbus TCP 基础端口。</summary>
        public int BasePvLoggerModbusPort { get; set; } = 1801;

        /// <summary>光伏 Logger 端口步长。</summary>
        public int PvLoggerPortStep { get; set; } = 1;

        /// <summary>光伏低压电表 Modbus TCP 基础端口。</summary>
        public int BasePvMeterModbusPort { get; set; } = 1901;

        /// <summary>光伏低压电表端口步长。</summary>
        public int PvMeterPortStep { get; set; } = 1;

        public int BasePvInverterModbusPort { get; set; } = 2101;
        public int PvInverterPortStep { get; set; } = 1;

        /// <summary>PCS PTP 对时（L2 + P2P，模拟器软件戳）。默认关闭，不影响既有功能。</summary>
        public PtpProtocolConfig Ptp { get; set; } = new();

        public bool EnableSel { get; set; }
        public int SelModbusPort { get; set; } = 2001;

        /// <summary>站用 SVG Modbus TCP 端口。</summary>
        public int SvgModbusPort { get; set; } = 2201;

        /// <summary>中压断路器 Modbus TCP 基础端口。每台组态三相断路器一路。</summary>
        public int BaseMvModbusPort { get; set; } = 2301;

        /// <summary>中压断路器端口步长。</summary>
        public int MvPortStep { get; set; } = 1;

        /// <summary>并网柴发 Modbus TCP 端口（单台 simDg1）。</summary>
        public int BaseDgModbusPort { get; set; } = 2401;

        /// <summary>柴发端口步长（为后续多台预留）。</summary>
        public int DgPortStep { get; set; } = 1;

        /// <summary>STS 静态转换开关 Modbus TCP 基础端口（每台 STS 支路一路，simStsN）。</summary>
        public int BaseStsModbusPort { get; set; } = 2501;

        /// <summary>STS 端口步长。</summary>
        public int StsPortStep { get; set; } = 1;

        /// <summary>组态三相电表 Modbus TCP 基础端口（每块表一个 simMeterN，从 3001 起）。</summary>
        public int BaseMeterModbusPort { get; set; } = 3001;

        /// <summary>组态三相电表端口步长。</summary>
        public int MeterPortStep { get; set; } = 1;
    }

    /// <summary>组态三相断路器在协议层的角色。</summary>
    public enum MvBreakerRole
    {
        Other = 0,
        Main = 1,
        Unit = 2
    }

    /// <summary>一台组态三相断路器，对应一路 simMv。</summary>
    public sealed class MvBreakerEndpoint
    {
        public string NodeId { get; set; } = "";
        public string Label { get; set; } = "";
        public MvBreakerRole Role { get; set; }
        /// <summary>单元断时为 1-based 储能单元号；其它角色为 0。</summary>
        public int UnitId { get; set; }
        /// <summary>相邻交流母线的运行时 Id。其它断路器用它抄线电压。</summary>
        public string SourceBusId { get; set; } = "";
    }

    /// <summary>IEEE 1588 从钟：二层以太网 + 对等时延，本机软件时间戳。</summary>
    public sealed class PtpProtocolConfig
    {
        public bool Enabled { get; set; }

        /// <summary>网卡名。空则复用 <see cref="ProtocolConfig.EmuIec61850GooseInterface"/>；none/off 不收。</summary>
        public string? Interface { get; set; }

        public byte DomainNumber { get; set; }

        /// <summary>软件戳锁定阈值（ns）。默认 100 μs，勿按硬件 1 μs 设。</summary>
        public int LockThresholdNs { get; set; } = 100_000;

        public int SyncTimeoutSec { get; set; } = 3;
        public int HoldoverLimitSec { get; set; } = 300;

        /// <summary>软硬混戳路径不对称补偿（ns），现场标定后填写。</summary>
        public int AsymmetryCompensationNs { get; set; }

        /// <summary>守时晶振漂移（ppb），仅 Holdover 使用。</summary>
        public double OscillatorDriftPpb { get; set; } = 50;

        public int AcquireCycles { get; set; } = 3;
        public int PdelayIntervalMs { get; set; } = 1000;
        public ushort PortNumber { get; set; } = 1;
    }

    public class PcsDeviceConfig
    {
        public string Name { get; set; } = "PCS";
        /// <summary>
        /// PCS 爬坡参数覆盖项；为空时回退到 Runtime.PcsRamp。
        /// </summary>
        public PcsRampConfig? PcsRamp { get; set; }
    }

    public class BmsDeviceConfig
    {
        public string Name { get; set; } = "BMS";
        public int ClusterCount { get; set; } = 12;
        public int PackCount { get; set; } = 4;
        public int CellSeriesCount { get; set; } = 104;
        public int CellParallelCount { get; set; } = 1;
        public double CellNominalVoltage { get; set; } = 3.2;
        public double CellNominalCapacity { get; set; } = 314;
        public double CellInitialSoc { get; set; } = 0.5;
        /// <summary>已废弃：初始 SOC 不再施加随机扰动，保留仅兼容旧配置 JSON。</summary>
        public double CellInitialSocRandomRange { get; set; } = 0;
        public double PackInternalResistance { get; set; } = 0.05;
        public double ClusterInternalResistance { get; set; } = 0.1;
        public double RackInternalResistance { get; set; } = 0.02;

        /// <summary>堆内簇间被动均衡；缺省启用并采用内置建议值。</summary>
        public BmsPassiveBalanceConfig PassiveBalance { get; set; } = new();
    }

    /// <summary>BMS 堆内簇间被动均衡（appsettings / BmsDeviceConfig）。</summary>
    public class BmsPassiveBalanceConfig
    {
        public bool Enabled { get; set; } = true;
        /// <summary>启动阈值：簇间 SOC 差（0~1），建议 0.02。</summary>
        public double StartSocDelta { get; set; } = 0.02;
        /// <summary>停止阈值（回滞），建议 0.01。</summary>
        public double StopSocDelta { get; set; } = 0.01;
        /// <summary>泄放倍率，建议 0.02C。</summary>
        public double BalanceCRate { get; set; } = 0.02;
        /// <summary>仅小电流/静置时均衡。</summary>
        public bool IdleOnly { get; set; } = true;
        /// <summary>IdleOnly 堆电流门槛 (A)，建议 10。</summary>
        public double IdleCurrentThresholdA { get; set; } = 10.0;
        /// <summary>高于最低簇 SOC 多少才泄放，建议 0.01。</summary>
        public double BleedAboveMinMargin { get; set; } = 0.01;
    }

    /// <summary>
    /// EMU 内协议分组（EMU → group → PCS 支路）：纯协议聚合层，不产生电气动作。
    /// 组内 PCS/BMS 按位对齐；组级断路器/电表仅作为协议镜像存在。
    /// </summary>
    public class EmuGroupConfig
    {
        public string Name { get; set; } = "Group";
        /// <summary>本组 PCS 配置。</summary>
        public List<PcsDeviceConfig> Pcs { get; set; } = new();
        /// <summary>本组 BMS 配置；与组内 PCS 按位对齐，缺位用默认配置补齐。</summary>
        public List<BmsDeviceConfig> Bms { get; set; } = new();
        /// <summary>组态绑定到本组的断路器节点名称（可选，协议镜像）。</summary>
        public string? BreakerName { get; set; }
        /// <summary>组态绑定到本组的电表节点名称列表（可选，协议镜像；允许多台）。</summary>
        public List<string> MeterNames { get; set; } = new();
        /// <summary>与 <see cref="MeterNames"/> 按索引对齐的计量方向；缺省（或短于名称列表）按正向。</summary>
        public List<MeterDirection> MeterDirections { get; set; } = new();

        /// <summary>本组 PCS 台数。</summary>
        public int PcsCount => Pcs?.Count ?? 0;
    }

    public class EssUnitConfig
    {
        public string Name { get; set; } = "Unit";
        /// <summary>本单元所接站用母线分段序号（0 基，对应 StationSectionRuntimeConfig.Index）；旧配置默认第一段。</summary>
        public int StationSectionIndex { get; set; }
        /// <summary>本单元 PCS 配置；为空时默认 2 台（向后兼容）。</summary>
        public List<PcsDeviceConfig> Pcs { get; set; } = new();
        /// <summary>本单元 BMS 配置；与 PCS 通道 1:1，为空时默认 2 台。</summary>
        public List<BmsDeviceConfig> Bms { get; set; } = new();

        /// <summary>本单元是否绑定单元高压断路器（组态断路器节点归入 EMU）；缺省 true 兼容既有配置。</summary>
        public bool HasUnitBreaker { get; set; } = true;
        /// <summary>组态绑定到本单元的断路器节点名称（未绑定时为 null）。</summary>
        public string? UnitBreakerName { get; set; }
        /// <summary>本单元是否绑定单元电表（组态电表节点归入 EMU）；缺省 true 兼容既有配置。</summary>
        public bool HasUnitMeter { get; set; } = true;
        /// <summary>组态绑定到本单元的电表节点名称（未绑定时为 null）。</summary>
        public string? UnitMeterName { get; set; }
        /// <summary>单元电表所接运行时母线 Id；空则仍按 PCS 交流母线镜像。</summary>
        public string? UnitMeterSourceBusId { get; set; }
        /// <summary>单元电表计量方向；缺省正向。</summary>
        public MeterDirection UnitMeterDirection { get; set; } = MeterDirection.Forward;
        /// <summary>组态绑定到本单元的单元变节点名称（可选，仅镜像展示）。</summary>
        public string? UnitTransformerName { get; set; }

        /// <summary>本单元绑定的双耳变压器（1～2 台，按画布 Y/X）；空则走两绕组隐式单元变。</summary>
        public List<SplitTransformerRuntimeConfig> SplitTransformers { get; set; } = new();

        /// <summary>第一台双耳箱变；兼容只写单对象的旧 overlay。</summary>
        public SplitTransformerRuntimeConfig? SplitTransformer { get; set; }

        /// <summary>解析本单元生效的双耳箱变列表（优先 <see cref="SplitTransformers"/>）。</summary>
        public IReadOnlyList<SplitTransformerRuntimeConfig> ResolveSplitTransformers()
        {
            if (SplitTransformers is { Count: > 0 })
                return SplitTransformers.Where(s => s is { Present: true }).Take(2).ToList();
            if (SplitTransformer is { Present: true })
                return new[] { SplitTransformer };
            return Array.Empty<SplitTransformerRuntimeConfig>();
        }

        /// <summary>本单元下属 EMU 分组（EMU → group → PCS 支路）；为空时保持扁平构成（向后兼容）。</summary>
        public List<EmuGroupConfig> Groups { get; set; } = new();

        /// <summary>本单元是否按 group 分层构成。</summary>
        public bool HasGroups => Groups is { Count: > 0 };

        /// <summary>本单元下属 PCS 台数；分组构成时为各组之和，未配置 Pcs 时回退 2。</summary>
        public int PcsCount
        {
            get
            {
                if (HasGroups)
                {
                    int sum = Groups.Sum(g => g.PcsCount);
                    if (sum > 0) return sum;
                }
                return Pcs is { Count: > 0 } ? Pcs.Count : 2;
            }
        }
    }

    /// <summary>组态双耳变压器运行时补丁：每 EMU 至多 2 台，两耳 PCS 按连线归类。</summary>
    public sealed class SplitTransformerRuntimeConfig
    {
        public bool Present { get; set; }
        public string? Name { get; set; }
        public double PrimaryVoltage { get; set; } = 35000;
        public double SecondaryVoltage { get; set; } = 690;
        public double RatedPowerKva { get; set; } = 6300;
        public double ImpedancePercent { get; set; } = 6;
        public double SplitImpedancePercent { get; set; } = 8;
        public double SplitRatio { get; set; } = 0.5;
        public double NoLoadLoss { get; set; } = 80;
        public double LoadLoss { get; set; } = 400;
        /// <summary>本单元内 PCS 序号（0 基）归入左耳；未出现在任一侧的默认左耳。</summary>
        public List<int> LeftEarPcsIndices { get; set; } = new();
        public List<int> RightEarPcsIndices { get; set; } = new();
    }

    /// <summary>储能单元列表（对应 appsettings.json: EssUnits 节，绑定到 <see cref="SimulatorConfig.Devices"/>）</summary>
    public static class EssUnitsConfig
    {
        public const string Section = "EssUnits";
    }

    /// <summary>光伏单元运行时配置（组态 overlay / Simulator.PvUnits）。</summary>
    public sealed class PvUnitRuntimeConfig
    {
        public string Name { get; set; } = "PV";
        /// <summary>本光伏单元所接站用母线分段序号（0 基）；旧配置默认第一段。</summary>
        public int StationSectionIndex { get; set; }
        public int InverterCount { get; set; } = 16;
        public int StringCount { get; set; } = 16;
        public int ModulesPerString { get; set; } = 30;
        public double InverterRatedPowerKw { get; set; } = 320;
        public double? InverterRatedReactivePowerKvar { get; set; }
        public double InverterMaxPowerKw { get; set; } = 352;
        public double InverterEfficiency { get; set; } = 0.99;
        public double InverterAcVoltageV { get; set; } = 690;
        public double UnitXfPrimaryV { get; set; } = 35000;
        public double UnitXfSecondaryV { get; set; } = 690;
        public double UnitXfRatedKva { get; set; } = 5120;
        /// <summary>箱变空载损耗（W），对齐 <see cref="UnitTransformerConfig.NoLoadLoss"/>。</summary>
        public double UnitXfNoLoadLossW { get; set; } = 100;
        /// <summary>箱变负载损耗（W），对齐 <see cref="UnitTransformerConfig.LoadLoss"/>。</summary>
        public double UnitXfLoadLossW { get; set; } = 200;
        public double UnitXfImpedancePercent { get; set; } = 5;
        public double UnitXfNoLoadCurrentPercent { get; set; } = 2;
        public double DcVoltageMin { get; set; } = 500;
        public double DcVoltageMax { get; set; } = 1500;
        public string ModuleModel { get; set; } = "TSM-NEG21C.20Q";
        /// <summary>地面反射（0–1），作为方阵 A/B 反照率初值；0 表示关闭双面增益。</summary>
        public double GroundAlbedo { get; set; }
        /// <summary>投运年限；0 表示新产品、无衰减。</summary>
        public double OperatingYears { get; set; }
    }

    /// <summary>
    /// 单台 35 kV 并网柴发配置（Simulator.DieselGenerator / 组态 overlay.DieselGenerator）。
    /// 默认并网 PQ；可选 EnableIslandMode 在主断隔离后转孤岛 V/f（不自动启停）。
    /// </summary>
    public sealed class DieselGeneratorConfig
    {
        public const string Section = "DieselGenerator";

        public string Name { get; set; } = "柴发1";
        public double AcNominalLineVoltageV { get; set; } = 35000;
        public double FrequencyNominalHz { get; set; } = 50;
        /// <summary>
        /// 柴油机建立电压/注入功率的运行时母线。默认 BUS_35（站用母线）；
        /// 直连 35 kV STS A 路时为 BUS_35_MAINS 专用电源分区，不再注入站用 BUS_35。
        /// </summary>
        public string HostBusId { get; set; } = "BUS_35";
        public double RatedPowerKw { get; set; } = 1000;
        public double RatedPowerFactor { get; set; } = 0.8;
        /// <summary>允许调度的有功下限（kW）；仅约束并网出力，不阻断空载运行。</summary>
        public double MinActivePowerKw { get; set; }
        /// <summary>最大有功（kW）；≤0 时取额定有功。仍受额定视在功率约束。</summary>
        public double MaxActivePowerKw { get; set; }
        /// <summary>并网有功速率（kW/s）；≤0 表示阶跃无爬坡。</summary>
        public double RampKwPerSec { get; set; } = 200;
        public double StartDelaySec { get; set; } = 10;
        /// <summary>启动超时（s）；≤0 关闭。正常运行会在 StartDelaySec 后进入 Ready，超时仅用于异常配置或故障注入。</summary>
        public double StartTimeoutSec { get; set; } = 15;
        public double WarmupSec { get; set; } = 30;
        /// <summary>机组出口断路器同期电压允许偏差（相对额定线电压，%）。</summary>
        public double SyncVoltageTolerancePercent { get; set; } = 5;
        /// <summary>同期频率允许偏差（Hz）。</summary>
        public double SyncFrequencyToleranceHz { get; set; } = 0.2;
        public double SyncConfirmSec { get; set; } = 1;
        /// <summary>同期等待超时（s）；≤0 关闭。</summary>
        public double SyncTimeoutSec { get; set; } = 15;
        /// <summary>同期允许的转子—电网相角差（度，取 [-180,180] 最短差）。</summary>
        public double SyncPhaseAngleToleranceDeg { get; set; } = 10;
        /// <summary>同期调速器允许相对母线频率的最大滑差（Hz）。</summary>
        public double SyncSlipHz { get; set; } = 0.5;
        /// <summary>相角差每度对应的调速修正量（Hz/度），用于把转子牵引到零相角差。</summary>
        public double SyncPhasePullHzPerDeg { get; set; } = 0.05;
        /// <summary>起动时转子相对电网的初始相角（度），仅用于同期与测试；0 为已对齐的理想初值。</summary>
        public double InitialPhaseAngleDeg { get; set; }
        public double UnloadSec { get; set; } = 30;
        public double CooldownSec { get; set; } = 60;
        /// <summary>反向有功告警阈值（kW）：有功命令低于该负值时报逆功率，不向母线反送。</summary>
        public double ReversePowerAlarmThresholdKw { get; set; } = 10;
        /// <summary>是否允许主断已隔离的失电母线由柴发建压并转入孤岛带载。默认关闭，保持旧保护行为。</summary>
        public bool EnableIslandMode { get; set; }
        /// <summary>主断已分后确认失电/转孤岛的延时（s）。</summary>
        public double IslandLossConfirmSec { get; set; } = 0.5;
        /// <summary>孤岛建压斜坡时长（s）；0 表示阶跃。</summary>
        public double IslandVoltageRampSec { get; set; } = 1.0;
        /// <summary>孤岛建压完成判据的电压下限/上限（pu）。</summary>
        public double IslandVoltageMinPu { get; set; } = 0.95;
        public double IslandVoltageMaxPu { get; set; } = 1.05;
        public double IslandFrequencyMinHz { get; set; } = 49.5;
        public double IslandFrequencyMaxHz { get; set; } = 50.5;
        /// <summary>电压频率进入允许窗口后的确认时间（s）。</summary>
        public double IslandBuildConfirmSec { get; set; } = 0.2;
        /// <summary>孤岛带载建立后第一组负荷投入前的等待（s）。</summary>
        public double IslandLoadPickupDelaySec { get; set; } = 1.0;
        /// <summary>相邻优先级负荷/负荷组的投入间隔（s）。</summary>
        public double IslandLoadPickupIntervalSec { get; set; } = 0.5;
        /// <summary>市电恢复判定窗口：电压 pu 与频率 Hz，连续稳定后允许同期并网。</summary>
        public double GridRestoreVoltageMinPu { get; set; } = 0.90;
        public double GridRestoreVoltageMaxPu { get; set; } = 1.10;
        public double GridRestoreFrequencyMinHz { get; set; } = 49.5;
        public double GridRestoreFrequencyMaxHz { get; set; } = 50.5;
        public double GridRestoreConfirmSec { get; set; } = 5.0;
        /// <summary>恢复并网满足同期条件后是否自动请求主断合闸；默认关闭，走受控回并。</summary>
        public bool AutoReconnectOnGridRestore { get; set; }
    }

    /// <summary>孤岛模式下按优先级投切的负荷（当前仅接 35 kV 站用母线 BUS_35）。</summary>
    public sealed class IslandLoadConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string BusId { get; set; } = "BUS_35";
        /// <summary>数字越小越关键，越晚切除；第一轮投入按该顺序。</summary>
        public int Priority { get; set; } = 1;
        /// <summary>消耗有功（kW，正数）。</summary>
        public double ActivePowerKw { get; set; }
        /// <summary>消耗无功（kvar，正数表示感性负载）。</summary>
        public double ReactivePowerKvar { get; set; }
    }

    /// <summary>顶层仿真器配置（对应 appsettings.json: Simulator 节）</summary>
    public class SimulatorConfig
    {
        public const string Section = "Simulator";

        public RuntimeConfig Runtime { get; set; } = new();
        public ProtocolConfig Protocol { get; set; } = new();
        public List<EssUnitConfig> Devices { get; set; } = new();
        public List<PvUnitRuntimeConfig> PvUnits { get; set; } = new();
        /// <summary>
        /// 组态工程是否含站级发电设备。为 false 时允许全部发电资产位于 STS 受保护输出侧，
        /// 不再回退创建一台默认站级储能单元。
        /// </summary>
        public bool HasStationGeneration { get; set; } = true;
        /// <summary>可选的单台 35 kV 并网柴发。null 表示工程未配置柴发。</summary>
        public DieselGeneratorConfig? DieselGenerator { get; set; }
        /// <summary>柴发孤岛模式下按优先级自动投切的 35 kV 负荷；默认空。</summary>
        public List<IslandLoadConfig> IslandLoads { get; set; } = new();

        /// <summary>
        /// 可选的 STS 受保护负载支路。默认空，不改变既有工程；B 路接载许可仍需运行时由 B 区控制器注册。
        /// </summary>
        public List<StsBranchRuntimeConfig> StsBranches { get; set; } = new();

        /// <summary>
        /// 写死测试工程 Id。空表示普通工程，端口计划仍按 appsettings 与 protocol-ports.json。
        /// </summary>
        public string StationProfileId { get; set; } = "";

        /// <summary>是否投入站用 SVG。默认关闭，不改变既有母线功率。</summary>
        public bool EnableSvg { get; set; }

        /// <summary>SVG 额定容量（kvar）。</summary>
        public double SvgRatedCapacityKvar { get; set; } = 10000;

        /// <summary>组态三相断路器清单，顺序即 simMv 序号。无组态时为空。</summary>
        public List<MvBreakerEndpoint> MvBreakers { get; set; } = new();

        /// <summary>
        /// 组态站用母线分段（每段由一台主变供电）。空或仅一项时保持单母线旧行为；
        /// 多项时运行时按各段分别聚合潮流/传播电压。
        /// </summary>
        public List<StationSectionRuntimeConfig> StationSections { get; set; } = new();

        /// <summary>
        /// 组态三相电表清单（全部只读现场表），顺序即 simMeter 序号。
        /// 由 overlay 注入；无组态/appsettings 老配置时为空，保留 simEm。
        /// </summary>
        public List<EssSimulator.EssDeviceSimModel.Model.MeterInstanceConfig> Meters { get; set; } = new();

        public int EssUnitCount => Devices?.Count ?? 0;
        public int PvUnitCount => PvUnits?.Count ?? 0;

        /// <summary>
        /// 储能单元数。无储能且无光伏时回退 1（兼容空 Devices 的旧 appsettings）；
        /// 纯光伏工程为 0，不伪造 BMS/PCS。
        /// </summary>
        public int EffectiveEssUnitCount
        {
            get
            {
                int ess = EssUnitCount;
                if (ess > 0) return ess;
                if (!HasStationGeneration) return 0;
                if (PvUnitCount > 0) return 0;
                return 1;
            }
        }

        // 兼容旧代码的便捷属性（由新结构推导）
        /// <summary>PCS/BMS 通道总数 = 各储能单元 PCS 台数之和。</summary>
        public int UnitCount => GetPcsDeviceConfigs().Count;
        public int BaseModbusPort => Protocol.BaseBmsModbusPort;
        public int PcsModbusPort => Protocol.BaseEmuModbusPort;
        public int EmModbusPort => Protocol.EmModbusPort;
        public double IntegrationStepMultiplier => Runtime.IntegrationStepMultiplier;

        /// <summary>各储能单元下属 PCS 台数（未配置单元回退 2）。</summary>
        public IReadOnlyList<int> GetPcsCountsPerUnit()
        {
            var list = new List<int>();
            foreach (var unit in ResolveEssUnitsOrFallback())
                list.Add(unit.PcsCount);
            return list;
        }

        public IReadOnlyList<BmsDeviceConfig> GetBmsDeviceConfigs()
        {
            var list = new List<BmsDeviceConfig>();
            var units = ResolveEssUnitsOrFallback();
            foreach (var unit in units)
            {
                if (unit.HasGroups)
                {
                    // 分组构成：BMS 在组内与 PCS 按位对齐
                    foreach (var group in unit.Groups)
                    {
                        var bms = group.Bms ?? new List<BmsDeviceConfig>();
                        for (int i = 0; i < group.PcsCount; i++)
                            list.Add(i < bms.Count ? bms[i] : new BmsDeviceConfig());
                    }
                    continue;
                }

                int n = unit.PcsCount;
                var unitBms = unit.Bms ?? new List<BmsDeviceConfig>();
                for (int i = 0; i < n; i++)
                    list.Add(i < unitBms.Count ? unitBms[i] : new BmsDeviceConfig());
            }
            return list;
        }

        public IReadOnlyList<PcsDeviceConfig> GetPcsDeviceConfigs()
        {
            var list = new List<PcsDeviceConfig>();
            var units = ResolveEssUnitsOrFallback();
            foreach (var unit in units)
            {
                if (unit.HasGroups)
                {
                    // 分组构成：按 group 顺序展平
                    foreach (var group in unit.Groups)
                        list.AddRange(group.Pcs ?? new List<PcsDeviceConfig>());
                    continue;
                }

                int n = unit.PcsCount;
                var pcs = unit.Pcs ?? new List<PcsDeviceConfig>();
                for (int i = 0; i < n; i++)
                    list.Add(i < pcs.Count ? pcs[i] : new PcsDeviceConfig());
            }
            return list;
        }

        /// <summary>储能单元构成（含分组）；空配置时回退默认单机组，纯光伏工程为空。</summary>
        public IReadOnlyList<EssUnitConfig> ResolveEssUnitsOrFallback()
        {
            if (Devices is { Count: > 0 })
                return Devices;
            if (!HasStationGeneration)
                return Array.Empty<EssUnitConfig>();
            if (PvUnitCount > 0)
                return Array.Empty<EssUnitConfig>();
            return new List<EssUnitConfig> { new() };
        }
    }

    /// <summary>PCS 物理参数配置（对应 appsettings.json: Pcs 节）</summary>
    public class PcsPhysicalConfig
    {
        public const string Section = "Pcs";

        public double RatedPower { get; set; } = 1725;
        public double MaxPower { get; set; } = 1897.5;
        public double Efficiency { get; set; } = 0.99;
        public double DcVoltageRangeMin { get; set; } = 1000;
        public double DcVoltageRangeMax { get; set; } = 1500;
        /// <summary>交流侧电压下限 (V)；0 表示不启用欠压异常判断。</summary>
        public double AcVoltageRangeMin { get; set; }
        /// <summary>交流侧电压上限 (V)；0 表示不启用过压异常判断。</summary>
        public double AcVoltageRangeMax { get; set; }
        public double AcVoltageNominal { get; set; } = 690;
        public double FrequencyNominal { get; set; } = 50;
        public double MaxCurrent { get; set; } = 1588;
        /// <summary>线损相关系数（用于并网电压折算）</summary>
        public double GridLossCoefficient { get; set; } = 0.01;

        /// <summary>离网 V/f：有效电压向命令值过渡的最长仿真时间（ms），默认 100ms 内完成建压/降压。</summary>
        public double IslandVoltageRampDurationMs { get; set; } = 100;

        /// <summary>黑启动：孤岛电压设定与有效值每差 1V 对应的有功调节量（kW，正放）。</summary>
        public double BlackStartActivePowerGainKwPerVolt { get; set; } = 2.174;

        /// <summary>黑启动自动有功上限（kW）。</summary>
        public double BlackStartMaxActivePowerKw { get; set; } = 200;

        /// <summary>建压过程中按有效电压百分比附加的励磁有功（占额定功率比例，0–1）。</summary>
        public double BlackStartMagnetizingPowerFraction { get; set; } = 0.02;

        /// <summary>判定 690V 母线已带电的电压比例（相对 AcVoltageNominal，默认 0.85≈587V）。</summary>
        public double BlackStartBusEnergizedFraction { get; set; } = 0.85;

        /// <summary>黑启动准备阶段时长（ms）：DC 就绪自检，AC 保持 0。</summary>
        public double BlackStartPrechargeDelayMs { get; set; } = 300;

        /// <summary>软启动电压爬坡速率（V/s，线电压）。默认 138 保证 0→690 V 可在 5 s 内完成。</summary>
        public double BlackStartVoltageRampVs { get; set; } = 138;

        /// <summary>构网电压上升斜率（V/s）。≤0 表示未设，工厂取 max(BlackStartVoltageRampVs, Vnom/5)。</summary>
        public double VoltageRampUpVs { get; set; }

        /// <summary>构网电压下降斜率（V/s）。≤0 表示与上升斜率相同。</summary>
        public double VoltageRampDownVs { get; set; }

        /// <summary>构网 Q-V 下垂使能。</summary>
        public bool QvDroopEnabled { get; set; } = true;

        /// <summary>下垂系数 nq（V/kvar）。≤0 表示按 4% Vnom / 额定功率 计算。</summary>
        public double QvDroopCoefficientVPerKvar { get; set; }

        /// <summary>无功死区（kvar）。≤0 表示 2% 额定功率。</summary>
        public double QvDroopDeadbandKvar { get; set; }

        /// <summary>下垂无功工作点 Q0（kvar）。</summary>
        public double QvDroopQ0Kvar { get; set; }

        /// <summary>true 时仅软起结束后才下垂，软起段 Vref=Vramp。</summary>
        public bool QvDroopEnableAfterSoftStartOnly { get; set; }

        /// <summary>Vref 上限（相对 Vnom 的标幺）。≤0 视为 1.10。</summary>
        public double QvDroopVmaxPu { get; set; } = 1.10;

        /// <summary>构网 P-f 下垂使能。单机空载时 P≈0，频率仍为额定。</summary>
        public bool PfDroopEnabled { get; set; } = true;

        /// <summary>下垂系数 mp（Hz/kW）。≤0 表示按额定功率跌 0.5 Hz。</summary>
        public double PfDroopCoefficientHzPerKw { get; set; }

        /// <summary>有功死区（kW）。≤0 表示 2% 额定功率。</summary>
        public double PfDroopDeadbandKw { get; set; }

        /// <summary>下垂有功工作点 P0（kW）。</summary>
        public double PfDroopP0Kw { get; set; }

        /// <summary>停机 PLL 使能门槛（相对 Vnom 标幺）。</summary>
        public double PllEnableVoltagePu { get; set; } = 0.20;

        /// <summary>PLL 跟踪时间常数（秒）。</summary>
        public double PllTauSec { get; set; } = 0.10;

        /// <summary>历史字段：预同步已改为「黑启动使能 + PLL 锁 + V/f/θ 窗口」，不再用母线电压门槛。</summary>
        public double PreSyncEnableVoltagePu { get; set; } = 0.70;

        /// <summary>预同步电压窗口（标幺）。</summary>
        public double PreSyncVoltageWindowPu { get; set; } = 0.05;

        /// <summary>预同步频率窗口（Hz）。</summary>
        public double PreSyncFrequencyWindowHz { get; set; } = 0.2;

        /// <summary>预同步相位窗口（度）。</summary>
        public double PreSyncPhaseWindowDeg { get; set; } = 10;

        /// <summary>软启动起始频率（Hz）。</summary>
        public double BlackStartFrequencyStartHz { get; set; } = 47;

        /// <summary>频率爬升最大速率（Hz/s）。</summary>
        public double BlackStartFrequencyRampHzPerSec { get; set; } = 12;

        /// <summary>建压期无功电压支撑（kvar/V，正=升压）。</summary>
        public double BlackStartReactiveVoltageGainKvarPerV { get; set; } = 4.0;

        /// <summary>建压期交流电流限幅（相对 MaxCurrent 比例，0–1）。</summary>
        public double BlackStartCurrentLimitFraction { get; set; } = 0.45;

        /// <summary>
        /// 黑启动稳态站用电分担（空载铁损+线损、励磁无功）：
        /// AllOnBus=已构网 PCS 按并机接手系数分摊（后机切入后斜坡接手）；
        /// LeaderOnly=仅建压机（有效电压最高者）承担，从机不重复励磁/空载。
        /// </summary>
        public string BlackStartSteadyLossShareMode { get; set; } = "AllOnBus";

        /// <summary>活母线并机后站用电/励磁无功接手斜坡时间（秒）。≤0 视为立即均分。</summary>
        public double BlackStartJoinShareRampSec { get; set; } = 5.0;

        // 暂态建模参数
        public double TransientSubStepMs { get; set; } = 10;
        public double VoltageControllerTauMs { get; set; } = 15;
        public double InrushPeakMultiplier { get; set; } = 6.0;
        public double InrushDecayTauMs { get; set; } = 300;
        public double InrushTriggerVoltageFrac { get; set; } = 0.15;
        public double DvDtTripThresholdVPerSec { get; set; } = 500;
        public double DvDtRideThroughMs { get; set; } = 100;
    }

    /// <summary>变压器参数配置（对应 appsettings.json: Transformer 节）</summary>
    public class TransformerConfig
    {
        public const string Section = "Transformer";

        public double RatedPower { get; set; } = 2500;
        public double PrimaryVoltage { get; set; } = 220000;
        public double SecondaryVoltage { get; set; } = 35000;
        public double NoLoadLoss { get; set; } = 50;
        public double LoadLoss { get; set; } = 200;
        public double ImpedancePercent { get; set; } = 4;
        /// <summary>并网点无功-电压影响系数（1.0=按阻抗标称影响）</summary>
        public double ReactiveVoltageInfluenceCoefficient { get; set; } = 1.0;
        public double NoLoadCurrentPercent { get; set; } = 2;

        public bool MagnetizingInrushEnabled { get; set; } = true;
        public double MagnetizingInrushDvDtThresholdPuPerSec { get; set; } = 0.8;
        public double MagnetizingInrushPeakExtraMultipleOfRatedPrimary { get; set; } = 4.0;
        public double MagnetizingInrushDecayTimeConstantSec { get; set; } = 0.45;
        public double MagnetizingInrushMaxExtraMultipleOfRatedPrimary { get; set; } = 12.0;
        /// <summary>工程是否包含站用主变；false 时主断下游直接接到站用母线。</summary>
        public bool Present { get; set; } = true;
    }

    /// <summary>
    /// 一段由独立主变供电的站用母线（组态 overlay 生成）。单主变工程通常只有 1 段；
    /// 多台并联主变分别带独立 35 kV 母线时每台主变一段，运行时各自传播电压、汇总本段潮流。
    /// </summary>
    public sealed class StationSectionRuntimeConfig
    {
        /// <summary>0 基分段序号；0 段对应 <c>BUS_35</c>，其后 <c>BUS_35_S2</c>…</summary>
        public int Index { get; set; }
        public string Name { get; set; } = "";
        /// <summary>组态主变节点 Id（诊断）。</summary>
        public string TransformerNodeId { get; set; } = "";
        /// <summary>组态该主变二次侧出线第一段母线节点 Id（诊断）。</summary>
        public string TopologyBusId { get; set; } = "";
        public string BusId { get; set; } = "BUS_35";
        public TransformerConfig Transformer { get; set; } = new();
    }

    /// <summary>单元升压一体机变压器参数（对应 appsettings.json: UnitTransformer 节，35kV/690V）</summary>
    public class UnitTransformerConfig
    {
        public const string Section = "UnitTransformer";

        public double RatedPower { get; set; } = 2500;
        public double PrimaryVoltage { get; set; } = 35000;
        public double SecondaryVoltage { get; set; } = 690;
        public double NoLoadLoss { get; set; } = 50;
        public double LoadLoss { get; set; } = 200;
        public double ImpedancePercent { get; set; } = 4;
        public double ReactiveVoltageInfluenceCoefficient { get; set; } = 1.0;
        public double NoLoadCurrentPercent { get; set; } = 2;

        public bool MagnetizingInrushEnabled { get; set; } = true;
        public double MagnetizingInrushDvDtThresholdPuPerSec { get; set; } = 0.8;
        public double MagnetizingInrushPeakExtraMultipleOfRatedPrimary { get; set; } = 4.0;
        public double MagnetizingInrushDecayTimeConstantSec { get; set; } = 0.45;
        public double MagnetizingInrushMaxExtraMultipleOfRatedPrimary { get; set; } = 12.0;
    }

    /// <summary>负载仿真配置（对应 appsettings.json: Load 节）</summary>
    public class LoadConfig
    {
        public const string Section = "Load";

        /// <summary>有功计划负载（kW，仅允许 ≤0：负=用电消耗，正值禁止）</summary>
        public double ActivePowerPlan { get; set; } = 0;

        /// <summary>无功计划负载（kvar，可正可负）</summary>
        public double ReactivePowerPlan { get; set; } = 0;

        /// <summary>站用负载实际接入的运行时母线 Id；空表示沿用旧行为接到第一段 35 kV 母线。</summary>
        public string SourceBusId { get; set; } = "";
    }

    /// <summary>220kV 并网点（PCC）电压模型，与并网电表同侧（对应 appsettings.json: Pcc 节）</summary>
    public class PccConfig
    {
        public const string Section = "Pcc";

        /// <summary>PCC 额定线电压（V），默认 220kV</summary>
        public double NominalLineVoltage { get; set; } = 220000;

        /// <summary>并网点等效短路容量（MVA），用于 Q-V 灵敏度</summary>
        public double ShortCircuitMva { get; set; } = 750;

        /// <summary>无功引起的电压偏移限幅（±%，相对额定）</summary>
        public double MaxVoltageShiftPercent { get; set; } = 5;

        /// <summary>无功-电压影响系数（1.0=按 Q/Ssc 标称）</summary>
        public double ReactiveVoltageInfluenceCoefficient { get; set; } = 1.0;

        /// <summary>站内 35kV 母线额定线电压（V），由 PCC 电压按变比推导</summary>
        public double StationBusNominalLineVoltage { get; set; } = 35000;
    }
}
