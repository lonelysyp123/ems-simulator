namespace EssSimulator.EssDeviceSimModel.Capabilities
{
    public enum DeviceCapabilitySupport
    {
        Implemented,
        Partial,
        NotModeled
    }

    public sealed class DeviceModelCapability
    {
        public string Id { get; init; } = string.Empty;
        public DeviceCapabilitySupport Support { get; init; }
        public string Evidence { get; init; } = string.Empty;
        public string Note { get; init; } = string.Empty;
    }

    public sealed class DeviceModelParameter
    {
        public string Name { get; init; } = string.Empty;
        public string Unit { get; init; } = string.Empty;
        public string Purpose { get; init; } = string.Empty;
        public string RangeOrDefault { get; init; } = string.Empty;
    }

    /// <summary>
    /// 面向通用模型库的 Model Card：描述一类设备按自身物理/控制规律能做什么、
    /// 参数来自哪里、依赖什么假设、明确不模拟什么。卡片不含任何站级编排策略。
    /// </summary>
    public sealed class DeviceModelCard
    {
        public string ModelId { get; init; } = string.Empty;
        public DeviceModelFamily Family { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string Purpose { get; init; } = string.Empty;
        public IReadOnlyList<string> ElectricalPorts { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ControlModes { get; init; } = Array.Empty<string>();
        public IReadOnlyList<DeviceModelCapability> Capabilities { get; init; } =
            Array.Empty<DeviceModelCapability>();
        public IReadOnlyList<DeviceModelParameter> Parameters { get; init; } =
            Array.Empty<DeviceModelParameter>();
        public IReadOnlyList<string> Assumptions { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ExcludedBehaviors { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ValidationTests { get; init; } = Array.Empty<string>();
    }

    public static class DeviceModelCardRegistry
    {
        private static readonly IReadOnlyList<DeviceModelCard> Cards = Build();

        public static IReadOnlyList<DeviceModelCard> All => Cards;

        public static DeviceModelCard? Find(string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId))
                return null;
            return Cards.FirstOrDefault(c => string.Equals(c.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
        }

        public static DeviceModelCard GetRequired(string modelId) =>
            Find(modelId) ?? throw new KeyNotFoundException($"未找到设备模型卡片: {modelId}");

        private static IReadOnlyList<DeviceModelCard> Build()
        {
            return new[] { Pcs, Bms, Pv, DieselGenerator, Sts };
        }

        private static DeviceModelCard Pcs => new()
        {
            ModelId = "pcs",
            Family = DeviceModelFamily.Pcs,
            DisplayName = "储能变流器（PCS）",
            Purpose = "交直流双向功率变换；按铭牌与模式约束执行有功/无功指令，并支持并离网与黑启动本地控制。",
            ElectricalPorts = new[] { "ac: 三相交流端口", "dc: 直流端口（连接电池侧）" },
            ControlModes = new[] { "PQ 并网功率控制", "站级授权本地孤岛跟网", "离网电压/频率控制（V/f）", "黑启动建压/组网", "停机/待机" },
            Capabilities = new[]
            {
                Cap("active-power-bidirectional", DeviceCapabilitySupport.Implemented, "SetPowerCommand / PcsDevice.Ramp", "按自身额定/最大功率、爬坡、直流窗口及 BMS 包络运行。"),
                Cap("grid-following", DeviceCapabilitySupport.Implemented, "GridMode + 并网 PQ 路径 / PcsDevice.SetStationGridFollowerAuthorization", "并网电流受控；在约定本地母线电压/频率有效且经站级授权时，以同一 PQ/爬坡路径跟随非黑启动孤岛源。"),
                Cap("grid-forming-blackstart", DeviceCapabilitySupport.Partial, "PcsDevice.BlackStart / 黑启动互锁 / GridFormingArbiter", "支持离网建压与同组 PCS 并列构网；站级仲裁优先组高于柴油机，不等同于完整下垂/惯量或冲突源强制退网。"),
                Cap("local-protection-limits", DeviceCapabilitySupport.Partial, "CheckFaultConditions / 电流电压限制 / 保护标志", "包括直流窗口、过流、方向性 BMS 故障跳闸、过欠压告警等；未完整建模全部现场保护定值和 AC 穿越。"),
                Cap("pq-apparent-current-joint-clamp", DeviceCapabilitySupport.Implemented, "PcsDevice.ClampPqToCapability", "正常 PQ 的设定值与爬坡输出按 1.1×额定视在功率与额定电压下最大电流联合缩放 P/Q。"),
                Cap("fault-injection", DeviceCapabilitySupport.Partial, "DeviceControlFacade / PCS 控制入口", "现有故障控制与告警路径，不是通用故障波形注入器。")
            },
            Parameters = new[]
            {
                Param("ratedPowerKw", "kW", "额定有功功率", "由配置提供；正数"),
                Param("maxPowerKw", "kW", "最大充放有功边界", "由配置提供；≥额定功率"),
                Param("efficiency", "-", "转换效率", "0~1"),
                Param("acNominalLineVoltageV", "V", "交流额定线电压", "配置"),
                Param("frequencyHz", "Hz", "交流额定频率", "配置"),
                Param("maxCurrentA", "A", "交流最大电流", "配置"),
                Param("dcVoltageRangeMinV / dcVoltageRangeMaxV", "V", "直流运行窗口", "配置"),
                Param("ramp", "kW/s, s", "爬坡速率/延时/曲线", "由运行时 PCS 爬坡配置或工程参数覆盖")
            },
            Assumptions = new[]
            {
                "交流侧按三相平衡正序准稳态处理，直流侧为等效电池端口。",
                "离网 V/f 与黑启动按模型已有斜坡/限流/互锁实现，不自动承担未声明的站级调度权。",
                "正常 PQ 的 P/Q 指令按 BMS 有功包络、PCS 最大功率、1.1×额定视在功率与额定电压下最大电流联合缩放；电压偏离额定值时电流可能超过铭牌值并由保护判断，未声明全电压范围瞬时精确限流。",
                "黑启动/建压子系统带有站级激励、损耗分摊等输入，虽然底层控制在内，但不能把整个黑启动组合行为当作 PCS 独立决定。"
            },
            ExcludedBehaviors = new[]
            {
                "完整开关级/EMT 变流器模型、谐波/谐波谐振与逐开关保护。",
                "完整低电压穿越曲线、负序/不平衡控制和未配置的绝缘/硬件保护。",
                "自动确定多台 PCS 在黑启动/孤岛中的主从或无功均分——必须由站级控制器和联锁显式决定。",
                "未获站级授权时自动向失电/孤立母线反送；完整多源并列稳定、冲突活跃源强制退出及无扰切换尚未完成。"
            },
            ValidationTests = new[]
            {
                "EssSimulator.Tests.Devices.PcsQvDroopRampTests",
                "EssSimulator.Tests.Devices.PcsOvercurrentTests",
                "EssSimulator.Tests.Devices.PcsBlackStartTests",
                "EssSimulator.Tests.Devices.PcsPowerCapabilityLimitsTests",
                "EssSimulator.Tests.Combination.PvStorageDieselAcceptanceTests"
            }
        };

        private static DeviceModelCard Bms => new()
        {
            ModelId = "bms",
            Family = DeviceModelFamily.Bms,
            DisplayName = "电池管理与电池堆（BMS / Battery）",
            Purpose = "以等效电池堆/簇/单体模型提供 SOC、能量、充放电电流/功率边界与 BMS 保护；通过显式直流耦合把可用功率包络约束到 PCS，不承担站级功率分配。",
            ElectricalPorts = new[] { "dc: 直流电池端口" },
            ControlModes = new[] { "允许/禁止充放电（BMS 联锁）", "SOH/限流降额（已实现部分）" },
            Capabilities = new[]
            {
                Cap("state-of-charge-energy", DeviceCapabilitySupport.Implemented, "BatteryRackSimulator / BmsRackDevice", "SOC、电芯电压、容量、充放电能量。"),
                Cap("charge-discharge-limits", DeviceCapabilitySupport.Implemented, "BmsPowerLimitEnvelopeEvaluator / PcsBmsDcCouplingLink / PcsDevice.ApplyBmsPowerLimits", "BMS 按预测型 SOP（SOC/温度查表电流 + 候选电流预测端电压）计算允许充放电功率/电流快照；DTO 与 PCS 共用同一快照。PCS 分离 EMS 请求值与有效目标，功率点默认直流侧并按效率换算。保护/断链时零输出并锁存到新指令。"),
                Cap("bms-protection", DeviceCapabilitySupport.Implemented, "BmsRackProtection / CheckFaultConditions", "过压、欠压、过流、过温等状态/告警/禁充禁放路径。"),
                Cap("active-power-control", DeviceCapabilitySupport.NotModeled, "BMS 不是功率变换器", "P/Q 由 PCS 实现；BMS 只施加允许/限流边界。")
            },
            Parameters = new[]
            {
                Param("clusterCount / packCount / cellSeriesCount / cellParallelCount", "-", "电池构成", "配置"),
                Param("cellNominalVoltageV / cellNominalCapacityAh", "V / Ah", "单体标称", "配置"),
                Param("cellInitialSoc", "0~1", "初始 SOC", "配置"),
                Param("internalResistance", "Ω", "等效内阻", "配置"),
                Param("charge/discharge current/voltage limits", "A / V", "BMS 允许窗口和阈值", "配置/保护模型")
            },
            Assumptions = new[]
            {
                "电池单体/簇按等效电路与集总 SOC 处理；初始 SOC 可配置。",
                "Rack 内存在多套 SOC 口径（如最小簇/平均簇/最小包），当前没有统一为保守口径；组合与保护测试必须明确采用哪一口径。",
                "BMS 的可执行包络经标准 PcsBmsDcCouplingLink 施加到对应 PCS；未接入耦合的独立 PCS 不会被 BMS 限值约束。物理约定直流 +I=充电（入电池），DTO 方向映射保持一致。",
                "热状态/降额按已有热模型，不声称覆盖所有电化学老化机理。"
            },
            ExcludedBehaviors = new[]
            {
                "完整电化学/老化/析锂模型与所有厂家 BMS 专用故障。",
                "由 BMS 代替 PCS 下发站级功率；发电/负荷调度不属于 BMS。",
                "多堆/多簇的独立 BMS 拓扑寻址（当前 DTO 与联锁主要取第一堆），以及完整厂家专用诊断与保护。"
            },
            ValidationTests = new[]
            {
                "EssSimulator.Tests.Devices.BmsRackProtectionTests",
                "EssSimulator.Tests.Bms.BatteryStackOnlineClusterTests",
                "EssSimulator.Tests.Bms.CellModelPhysicsTests",
                "EssSimulator.Tests.Devices.BmsRackDeviceTests",
                "EssSimulator.Tests.Devices.BmsPowerLimitClosureTests"
            }
        };

        private static DeviceModelCard Pv => new()
        {
            ModelId = "pv",
            Family = DeviceModelFamily.Pv,
            DisplayName = "光伏单元（PV 阵列 / 逆变器 / 箱变）",
            Purpose = "把辐照、温度和组件模型转换为可用直流功率，经逆变器限发/MPPT 后作为受控交流馈线源接入。",
            ElectricalPorts = new[] { "dc: 组串/阵列", "ac: 逆变器交流侧 / 箱变高压侧" },
            ControlModes = new[] { "MPPT 最大功率跟踪", "限发（可用功率上限）", "停运/启停" },
            Capabilities = new[]
            {
                Cap("irradiance-temperature-iv", DeviceCapabilitySupport.Implemented, "PvModuleSimulator / PvStringSimulator / PvIrradianceModel", "含辐照、温度、入射角/反照率等已有模型；限发与效率。"),
                Cap("mppt-curtailment", DeviceCapabilitySupport.Implemented, "PvInverterDevice", "可用功率/限发/启停；不向直流侧倒送。"),
                Cap("active-reactive-power", DeviceCapabilitySupport.Partial, "PvInverterDevice / PvLogger / PvInverterProtocolData", "P 受可用功率/额定/MaxPower 约束，Q 在设备设定、协议设定和 Logger 汇总层均按 RatedReactivePowerKvar 强制；完整无功能力曲线/低电压穿越未覆盖。"),
                Cap("array-climate-and-degradation", DeviceCapabilitySupport.Implemented, "PvArrayClimate / PvModuleSpec", "环境温度、辐照等；不模拟全部现场遮挡/污渍分布。")
            },
            Parameters = new[]
            {
                Param("inverterCount", "-", "单元逆变器数量", "配置"),
                Param("ratedPowerKw / maxPowerKw", "kW", "单台逆变器有功能力", "配置"),
                Param("ratedReactivePowerKvar", "kvar", "无功能力", "配置；缺省沿用额定有功，设备层作为无功限值"),
                Param("moduleModel", "-", "光伏组件型号", "组件目录选型"),
                Param("modulesPerString / stringCount", "-", "组串构成", "配置"),
                Param("unit transformer ratios / impedance", "V / %", "箱变参数", "配置"),
                Param("environment temperature/irradiance/angle/albedo", "°C/W/m²/°/0~1", "气候输入", "运行时/计划曲线")
            },
            Assumptions = new[]
            {
                "PV 交流侧作为受辐照约束的电源；实际有功上限受 RatedPowerKw、可用直流、效率和限发共同约束。",
                "并网/离网功率调度由守恒规则和站级控制器约束，PV 自身不吸收有功。",
                "环境变量可独立设定或按已有气象模型生成。",
                "PV 是跟网型设备：没有孤岛建压/黑启动能力；主断分闸后随站用母线实际带电状态运行，可由构网 PCS/柴发维持的 35 kV 站内孤岛继续发电，不能在母线失压时自行开机或建压。当前仍是挂接固定 35 kV 母线的非一等电气设备。"
            },
            ExcludedBehaviors = new[]
            {
                "详细二极管/开关级逆变器、谐波、孤岛检测暂态与完整并网导则穿越。",
                "可逆储能功能、燃料/旋转惯量或站级调频资源调度。",
                "作为独立端口设备按任意母线/断路器挂接；当前按单元同构 16 台、A/B 两部分及固定母线假设实现。",
                "完整 Q(U)/无功能力曲线、低电压穿越和无功功率优先级在不同厂家间的专用策略。"
            },
            ValidationTests = new[]
            {
                "EssSimulator.Tests.Pv.PvInverterDeviceTests",
                "EssSimulator.Tests.Pv.PvModuleSimulatorTests",
                "EssSimulator.Tests.Pv.PvUnitDeviceTests",
                "EssSimulator.Tests.Pv.PvReactiveCapabilityTests"
            }
        };

        private static DeviceModelCard DieselGenerator => new()
        {
            ModelId = "diesel-generator",
            Family = DeviceModelFamily.DieselGenerator,
            DisplayName = "柴油发电机组",
            Purpose = "按启停时序、同期、容量和本地保护执行发电或孤岛建压；作为站内可用电源之一，不内嵌站级调度策略。",
            ElectricalPorts = new[] { "ac: 发电机出口三相交流端口（当前模型为 35 kV 侧接入）" },
            ControlModes = new[] { "停机/备用", "启动/暖机/同期", "并网 PQ", "孤岛 V/f 建压", "卸载/冷却" },
            Capabilities = new[]
            {
                Cap("start-stop-state-machine", DeviceCapabilitySupport.Implemented, "DieselGeneratorDevice.Step / 启停状态机", "手动启停、启动延时、暖机、同期、卸载冷却。"),
                Cap("pq-and-voltage-source", DeviceCapabilitySupport.Implemented, "DieselGeneratorDevice / 孤岛扩展", "并网 PQ 与孤岛 V/f（仅 EnableIslandMode）；相角/频差同期。"),
                Cap("local-protection-alarms", DeviceCapabilitySupport.Partial, "故障注入/告警/保护逻辑", "已有机组故障与告警；不是全量发动机/励磁保护库。"),
                Cap("automatic-start-stop", DeviceCapabilitySupport.NotModeled, "当前只提供手动命令", "启停由外部 EMS/站级控制器或操作员决定。")
            },
            Parameters = new[]
            {
                Param("ratedPowerKw / ratedPowerFactor", "kW / -", "额定有功/功率因数", "配置"),
                Param("startDelaySec / warmupSec / syncConfirmSec / unloadSec / cooldownSec", "s", "启停与同期时间", "配置"),
                Param("rampKwPerSec", "kW/s", "加载/卸荷速率", "配置"),
                Param("enableIslandMode", "bool", "是否允许失电后孤岛建压", "配置；默认关"),
                Param("islandLossConfirmSec / islandVoltageRampSec / gridRestoreConfirmSec", "s", "孤岛/恢复确认与建压时间", "配置"),
                Param("voltage/frequency limits and fault thresholds", "V/Hz", "电压频率保护定值", "配置")
            },
            Assumptions = new[]
            {
                "原动机/调速与励磁用简化机械与电气动态表示；稳频/稳压和爬坡受额定容量/功率因数限制。",
                "同期按频率/电压/相角差确认；并网后按 PQ 或跟随构网源运行，孤岛建压能力由配置启用。",
                "孤岛内负荷投切、备用容量预留和 B 许可由明示的站级协调器负责，不属于机组本身。"
            },
            ExcludedBehaviors = new[]
            {
                "完整发动机燃烧/调速器、AVR 电磁暂态与故障波形。",
                "自动启机/停机策略、柴油机与储能的经济/调度决策。",
                "多台机组任意并列调度（当前单台与固定 35 kV 适配边界见审计）。"
            },
            ValidationTests = new[]
            {
                "EssSimulator.Tests.Devices.DieselGeneratorDeviceTests",
                "EssSimulator.Tests.Devices.DieselGeneratorIslandTests",
                "EssSimulator.Tests.Devices.DieselIslandRuntimeTests"
            }
        };

        private static DeviceModelCard Sts => new()
        {
            ModelId = "sts",
            Family = DeviceModelFamily.Sts,
            DisplayName = "静态转换开关（STS）",
            Purpose = "在两个同档交流电源之间选择一路，先断后合向独立受保护负载供电；设备只负责本地源判据、切换和联锁。",
            ElectricalPorts = new[] { "A: 电源 A（例如市电等值点）", "B: 电源 B（例如实际站用母线）", "load: 受保护负载（并入支路模型）" },
            ControlModes = new[] { "A/B 人工转电", "失格自动切换（可禁用）", "自动回切（可禁用）", "断开保持/复位/故障锁存" },
            Capabilities = new[]
            {
                Cap("source-selection-break-before-make", DeviceCapabilitySupport.Implemented, "StsDevice.Step / StsSubsystem", "合格与接入确认、滞回、先断后合；通过许可决定目标是否可接。"),
                Cap("auto-transfer-and-retransfer", DeviceCapabilitySupport.Implemented, "StsDevice / StsDeviceConfig", "自动切换/回切可配置，回切延时为设备参数。"),
                Cap("independent-protected-load", DeviceCapabilitySupport.Implemented, "StsProtectedLoadBranch / StsPowerFlowAllocator", "受保护负载仅归当前 A/B 电源，不并入站用基础负荷。"),
                Cap("real-synchronization", DeviceCapabilitySupport.NotModeled, "StsDevice", "按电压/频率和许可；未计算两路相角差，非同期并列未建模。"),
                Cap("protection-and-fault-detail", DeviceCapabilitySupport.Partial, "StsDevice / 命令入口", "支持故障锁存/复位和过载退出；无晶闸管开路/短路、反时限、过温、机械旁路。")
            },
            Parameters = new[]
            {
                Param("voltageProfileId", "-", "电压档案（lv-380/lv-690/mv-10k/mv-35k）", "选择档案并校验"),
                Param("ratedCurrentA", "A", "额定电流", "配置；>0"),
                Param("ratedConductionLossKw", "kW", "额定电流下导通损耗", "≥0"),
                Param("poleCount", "-", "极数", "0=档案默认；4 极等受档案约束"),
                Param("preferredSource", "A|B", "首选电源", "配置"),
                Param("autoTransferEnabled / autoRetransferEnabled / autoRetransferDelaySec", "bool / s", "自动切换/回切", "配置"),
                Param("protectedLoadActivePowerKw / protectedLoadReactivePowerKvar", "kW / kvar", "独立受保护负载", "配置；非负有限/有限")
            },
            Assumptions = new[]
            {
                "两路电源按电压/频率窗口和外部容量许可判断；STS 不自行决定源容量、启停或备用可用性。",
                "先断后合，投入/退出有确认时间；不产生两电源并联。",
                "单台 STS 对应一个独立受保护负载；四档模型档案目前不等于任意电压等级组态都可用。"
            },
            ExcludedBehaviors = new[]
            {
                "真实相角差同期、并联运行、晶闸管动态/换流、毫秒切换波形和故障电流。",
                "过载反时限、晶闸管开路/短路、过温、机械检修旁路、现场母联闭锁。",
                "市电/柴油机容量判断与负荷优先级策略；这些属站级协调。"
            },
            ValidationTests = new[]
            {
                "EssSimulator.Tests.Sts.StsDeviceTests",
                "EssSimulator.Tests.Sts.StsSubsystemTests",
                "EssSimulator.Tests.Sts.StsDieselIslandIntegrationTests"
            }
        };

        private static DeviceModelCapability Cap(
            string id, DeviceCapabilitySupport support, string evidence, string note) => new()
        {
            Id = id,
            Support = support,
            Evidence = evidence,
            Note = note
        };

        private static DeviceModelParameter Param(
            string name, string unit, string purpose, string rangeOrDefault) => new()
        {
            Name = name,
            Unit = unit,
            Purpose = purpose,
            RangeOrDefault = rangeOrDefault
        };
    }
}
