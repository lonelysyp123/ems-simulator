namespace EssSimulator.Web.Topology
{
    /// <summary>内置组态基础模板（电网 / 母线 / 断路器 / 变压器 / 电表 / 负载 / SVG / 静态转换开关 / EMU 虚拟单元 / PCS / 光伏单元 / 并网柴发 / 光伏组串 / BMS / 直流母线）。</summary>
    public static class TopologyTemplates
    {
        public static IReadOnlyList<TopologyTemplate> All { get; } = BuildAll();

        public static TopologyTemplate? Get(string id) =>
            All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

        public const string TransformerId = "transformer";
        public const string SplitTransformerId = "split_transformer";
        public const string DieselGeneratorId = "diesel_generator";
        public const string StsId = "sts";
        /// <summary>每个 EMU 可绑定的双耳变压器上限（对应 4 台 PCS / 2 台箱变）。</summary>
        public const int MaxSplitTransformersPerEmu = 2;

        public static bool IsTransformerLike(string? templateId) =>
            string.Equals(templateId, TransformerId, StringComparison.OrdinalIgnoreCase)
            || IsSplitTransformer(templateId);

        public static bool IsSplitTransformer(string? templateId) =>
            string.Equals(templateId, SplitTransformerId, StringComparison.OrdinalIgnoreCase);

        public static bool IsSplitLeftEarPort(string? portId) =>
            portId != null && portId.StartsWith("ear_l_", StringComparison.OrdinalIgnoreCase);

        public static bool IsSplitRightEarPort(string? portId) =>
            portId != null && portId.StartsWith("ear_r_", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 交流快捷成组键。双耳变压器左右耳同在下侧，须各自成组；其余端口回落为空串，仍按 Side 分组。
        /// </summary>
        public static string AcPhaseBundleKey(string? portId)
        {
            if (IsSplitLeftEarPort(portId)) return "ear_l";
            if (IsSplitRightEarPort(portId)) return "ear_r";
            // STS 同侧有两组以上三相口：A 输入、B 输入、受保护负载输出必须各自成组，
            // 不能仅按 top/bottom 与相位配对，否则接到 B 路时会误配到先声明的 A 路。
            if (portId != null)
            {
                if (portId.StartsWith("a_in_", StringComparison.OrdinalIgnoreCase)) return "sts_a_in";
                if (portId.StartsWith("b_in_", StringComparison.OrdinalIgnoreCase)) return "sts_b_in";
                if (portId.StartsWith("out_", StringComparison.OrdinalIgnoreCase)) return "sts_out";
            }
            return "";
        }

        private static IReadOnlyList<TopologyTemplate> BuildAll() => new List<TopologyTemplate>
        {
            BuildGrid(),
            BuildAcBus(),
            BuildAcBreaker(),
            BuildTransformer(),
            BuildSplitTransformer(),
            BuildAcMeter(),
            BuildLoad(),
            BuildSvg(),
            BuildSts(),
            BuildEmu(),
            BuildEmuGroup(),
            BuildPcs(),
            BuildPvUnit(),
            BuildPvu(),
            BuildPvPcs(),
            BuildPvArray(),
            BuildDieselGenerator(),
            BuildBms(),
            BuildDcBus()
        };

        private static TopologyTemplate BuildGrid() => new()
        {
            Id = "grid",
            Name = "电网",
            Category = "电源",
            Description = "三相电压源。三个拐角表示 A/B/C 相，默认 220kV，可通过参数修改输出电压。",
            IsVoltageSource = true,
            Ports =
            {
                new() { Id = "a", Label = "A", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.2, VoltageParam = "outputVoltage", IsVoltageSourcePort = true },
                new() { Id = "b", Label = "B", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.5, VoltageParam = "outputVoltage", IsVoltageSourcePort = true },
                new() { Id = "c", Label = "C", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.8, VoltageParam = "outputVoltage", IsVoltageSourcePort = true }
            },
            Parameters =
            {
                new() { Key = "outputVoltage", Label = "输出线电压", Type = "number", Unit = "V", Min = 100, Description = "三相线电压额定值" },
                new() { Key = "frequencyHz", Label = "频率", Type = "number", Unit = "Hz", Min = 45, Max = 65 },
                new() { Key = "shortCircuitMva", Label = "短路容量", Type = "number", Unit = "MVA", Min = 1 }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["outputVoltage"] = 220000d,
                ["frequencyHz"] = 50d,
                ["shortCircuitMva"] = 750d
            }
        };

        private static TopologyTemplate BuildAcBus() => new()
        {
            Id = "ac_bus",
            Name = "三相母线",
            Category = "母线",
            Description = "由 A/B/C 三条独立线组成。上侧拐角每相仅接一台电压源（电网或变压器二次侧）或三相断路器；下侧拐角可挂多台负荷设备。带电由上一级传递：上一级带电且路径合闸，则本段母线带电。同一母线禁止两个电压源。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "a", Label = "A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2 },
                new() { Id = "b", Label = "B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5 },
                new() { Id = "c", Label = "C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8 },
                new() { Id = "a2", Label = "A'", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.2 },
                new() { Id = "b2", Label = "B'", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.5 },
                new() { Id = "c2", Label = "C'", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.8 }
            },
            Parameters =
            {
                new() { Key = "nominalVoltage", Label = "额定电压（只读/推导）", Type = "number", Unit = "V", Description = "由接入电压源决定；也可预填期望值用于匹配校验" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["nominalVoltage"] = 0d,
                ["name"] = "AC母线"
            }
        };

        /// <summary>
        /// 三相断路器：上/下各 A/B/C 拐角，中间为三相联动开关。
        /// 串联接入交流回路；对母线带电判定为透明穿越（合闸时电压源可经断路器给母线供电）。
        /// </summary>
        private static TopologyTemplate BuildAcBreaker() => new()
        {
            Id = "ac_breaker",
            Name = "三相断路器",
            Category = "开关",
            Description = "三相开关模型：上方 A/B/C 三个拐角，下方 A/B/C 三个拐角，中间为联动开关。可串联在电网与母线、母线与设备之间。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "a", Label = "A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "ratedVoltage" },
                new() { Id = "b", Label = "B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "ratedVoltage" },
                new() { Id = "c", Label = "C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "ratedVoltage" },
                new() { Id = "a2", Label = "A'", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.2, VoltageParam = "ratedVoltage" },
                new() { Id = "b2", Label = "B'", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.5, VoltageParam = "ratedVoltage" },
                new() { Id = "c2", Label = "C'", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.8, VoltageParam = "ratedVoltage" }
            },
            Parameters =
            {
                new() { Key = "ratedVoltage", Label = "额定线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "closed", Label = "合闸", Type = "boolean", Description = "三相联动；分闸时下游母线视为未带电（非主断时仅组态显示）" },
                new() { Key = "isMainBreaker", Label = "作为主断路器", Type = "boolean", Description = "勾选后与电站概览主断路器状态绑定；全工程有且仅能指定一个" },
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "可选；选择后本断路器归入该 EMU 虚拟单元，作为其单元高压断路器；每个 EMU 至多 1 台" },
                new() { Key = "groupId", Label = "所属 EMU 分组", Type = "group_select", Description = "可选；选择后本断路器归入该 EMU 分组（须先选所属 EMU），作为组级断路器协议镜像；每个分组至多 1 台" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["ratedVoltage"] = 220000d,
                ["closed"] = true,
                ["isMainBreaker"] = false,
                ["name"] = "断路器"
            }
        };

        private static TopologyTemplate BuildTransformer() => new()
        {
            Id = "transformer",
            Name = "变压器",
            Category = "变电",
            Description = "上下各三相拐角。通过一次/二次电压配置成各类变压器，要求上大下小。一次侧从母线取电（非电压源），二次侧向下游母线供电；接入母线时该侧电压须与母线匹配。",
            IsVoltageSource = false,
            Ports =
            {
                // 一次侧：受电端，不计入母线电压源
                new() { Id = "pri_a", Label = "H-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                new() { Id = "pri_b", Label = "H-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                new() { Id = "pri_c", Label = "H-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                // 二次侧：向低压母线供电
                new() { Id = "sec_a", Label = "L-A", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.2, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "sec_b", Label = "L-B", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.5, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "sec_c", Label = "L-C", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.8, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true }
            },
            Parameters =
            {
                new() { Key = "primaryVoltage", Label = "一次（上）线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "secondaryVoltage", Label = "二次（下）线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "ratedPowerKva", Label = "额定容量", Type = "number", Unit = "kVA", Min = 1 },
                new() { Key = "impedancePercent", Label = "短路阻抗", Type = "number", Unit = "%", Min = 0.1 },
                new() { Key = "noLoadLossW", Label = "空载损耗", Type = "number", Unit = "W", Min = 0 },
                new() { Key = "loadLossW", Label = "负载损耗", Type = "number", Unit = "W", Min = 0 },
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "可选；与所属光伏单元互斥。选择后本变压器归入该 EMU，作为其单元变压器；同一 EMU 可绑定多台" },
                new() { Key = "pvuId", Label = "所属光伏单元", Type = "pvu_select", Description = "可选；与所属 EMU 互斥。选择后本变压器作为该光伏单元的箱变，每个光伏单元一台。高压接 35 kV 集电，低压接光伏 PCS 的 690 V 母线" },
                new() { Key = "groupId", Label = "所属 EMU 分组", Type = "group_select", Description = "可选；选择后本变压器归入该 EMU 分组（须先选所属 EMU），作为组级变压器；同一分组可绑定多台" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["primaryVoltage"] = 220000d,
                ["secondaryVoltage"] = 35000d,
                ["ratedPowerKva"] = 31500d,
                ["impedancePercent"] = 4d,
                ["noLoadLossW"] = 100d,
                ["loadLossW"] = 200d
            }
        };

        /// <summary>
        /// 双耳变压器（分裂绕组箱变）：高压一组三相，低压左右耳各一组三相。
        /// 所属 EMU 可选；已选时每 EMU 至多 2 台。不做无功不平衡保护。
        /// </summary>
        private static TopologyTemplate BuildSplitTransformer() => new()
        {
            Id = SplitTransformerId,
            Name = "双耳变压器",
            Category = "变电",
            Description = "高压一侧、低压左右两耳（分裂绕组）。两耳须接到不同 690V 母线，禁止共母线；所属 EMU 可选，每个储能单元至多 2 台。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "pri_a", Label = "H-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                new() { Id = "pri_b", Label = "H-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                new() { Id = "pri_c", Label = "H-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "primaryVoltage", IsVoltageSourcePort = false },
                new() { Id = "ear_l_a", Label = "左-A", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.15, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "ear_l_b", Label = "左-B", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.25, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "ear_l_c", Label = "左-C", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.35, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "ear_r_a", Label = "右-A", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.65, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "ear_r_b", Label = "右-B", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.75, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true },
                new() { Id = "ear_r_c", Label = "右-C", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.85, VoltageParam = "secondaryVoltage", IsVoltageSourcePort = true }
            },
            Parameters =
            {
                new() { Key = "primaryVoltage", Label = "一次（上）线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "secondaryVoltage", Label = "二次（耳）线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "ratedPowerKva", Label = "额定容量（总）", Type = "number", Unit = "kVA", Min = 1, Description = "两耳合计；默认 6300 kVA，单耳一半" },
                new() { Key = "splitRatio", Label = "分裂比（左耳）", Type = "number", Min = 0.1, Max = 0.9, Description = "左耳容量占比，默认 0.5" },
                new() { Key = "impedancePercent", Label = "穿越短路阻抗", Type = "number", Unit = "%", Min = 0.1 },
                new() { Key = "splitImpedancePercent", Label = "分裂阻抗", Type = "number", Unit = "%", Min = 0.1, Description = "两低压绕组之间的阻抗，用于估算环流" },
                new() { Key = "noLoadLossW", Label = "空载损耗", Type = "number", Unit = "W", Min = 0 },
                new() { Key = "loadLossW", Label = "负载损耗", Type = "number", Unit = "W", Min = 0 },
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "可选；选择后本双耳变压器归入该 EMU，作为其单元箱变；每个 EMU 至多 2 台" },
                new() { Key = "groupId", Label = "所属 EMU 分组", Type = "group_select", Description = "可选；选择后本变压器归入该 EMU 分组（须先选所属 EMU）" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["primaryVoltage"] = 35000d,
                ["secondaryVoltage"] = 690d,
                ["ratedPowerKva"] = 6300d,
                ["splitRatio"] = 0.5d,
                ["impedancePercent"] = 6d,
                ["splitImpedancePercent"] = 8d,
                ["noLoadLossW"] = 80d,
                ["loadLossW"] = 400d
            }
        };

        /// <summary>
        /// 三相电表：上方三相拐角在模型层同时表示 PT 与 CT（统一测量抽头）。
        /// 属性中仍分别配置 PT 变比与 CT 变比；连线只需接母线三相一次即可同时取得电压与电流。
        /// </summary>
        private static TopologyTemplate BuildAcMeter() => new()
        {
            Id = "ac_meter",
            Name = "三相电表",
            Category = "测量",
            Description = "上方三个拐角为一次侧统一测量抽头（同时含 PT/CT）：接母线 A/B/C 即可。二次侧（PT 100V / CT 5A）由仿真固定，组态无需填写。属性「计量方向」选反向时，电流、功率、功率因数及正/反向电能累计整体取反（模拟 CT 极性接反），不改变实际潮流。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "pt_a", Label = "PT/CT-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "ptPrimaryVoltage" },
                new() { Id = "pt_b", Label = "PT/CT-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "ptPrimaryVoltage" },
                new() { Id = "pt_c", Label = "PT/CT-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "ptPrimaryVoltage" }
            },
            Parameters =
            {
                // 三拐角只建模一次侧挂点；二次额定在运行时固定为 PT 100V / CT 5A
                new() { Key = "ptPrimaryVoltage", Label = "额定线电压（一次）", Type = "number", Unit = "V", Min = 100, Description = "被测母线一次线电压，须与母线匹配" },
                new() { Key = "ctPrimaryCurrent", Label = "额定电流（一次）", Type = "number", Unit = "A", Min = 1, Description = "CT 一次额定电流" },
                new() { Key = "accuracyClass", Label = "精度等级", Type = "string" },
                new()
                {
                    Key = "direction",
                    Label = "计量方向",
                    Type = "select",
                    Options = new()
                    {
                        new() { Value = "Forward", Label = "正向" },
                        new() { Value = "Reverse", Label = "反向（电流/功率取反）" }
                    },
                    Description = "反向等价于 CT 极性接反：电流、有功/无功、功率因数及正/反向电能累计一起取反；不改变电站实际潮流"
                },
                new() { Key = "isPccMeter", Label = "作为并网点电表", Type = "boolean", Description = "勾选后与电站概览电表数据绑定；全工程有且仅能指定一个" },
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "可选；选择后本电表归入该 EMU 虚拟单元，作为其单元电表；每个 EMU 至多 1 台" },
                new() { Key = "groupId", Label = "所属 EMU 分组", Type = "group_select", Description = "可选；选择后本电表归入该 EMU 分组（须先选所属 EMU），作为组级电表协议镜像；每个分组可绑定多台" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["ptPrimaryVoltage"] = 220000d,
                ["ctPrimaryCurrent"] = 2000d,
                ["accuracyClass"] = "0.2S",
                ["direction"] = "Forward",
                ["isPccMeter"] = false
            }
        };

        /// <summary>
        /// 站用/馈线负载：纯有功消耗模型（有功仅允许 ≤0），无功可感性/容性。
        /// 应用组态后绑定电站概览「35kV 负载」有功/无功。
        /// </summary>
        private static TopologyTemplate BuildLoad() => new()
        {
            Id = "load",
            Name = "负载",
            Category = "负荷",
            Description = "有功消耗模型：有功仅能从电网取电（设定值 ≤0，负=消耗）；无功可正可负（感性/容性）。初始化默认有功/无功均为 0，并与主接线电站概览负载数据绑定。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "a", Label = "A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "ratedVoltage" },
                new() { Id = "b", Label = "B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "ratedVoltage" },
                new() { Id = "c", Label = "C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "ratedVoltage" }
            },
            Parameters =
            {
                new() { Key = "ratedVoltage", Label = "额定线电压", Type = "number", Unit = "V", Min = 100, Description = "接入母线电压等级，须与母线匹配" },
                new()
                {
                    Key = "activePowerKw",
                    Label = "有功功率",
                    Type = "number",
                    Unit = "kW",
                    Max = 0,
                    Description = "仅允许 ≤0：负值=消耗有功，禁止向电网释放（正值）"
                },
                new()
                {
                    Key = "reactivePowerKvar",
                    Label = "无功功率",
                    Type = "number",
                    Unit = "kvar",
                    Description = "可正可负：正/负分别对应容性或感性无功（与仿真约定一致）"
                },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["ratedVoltage"] = 220000d,
                ["activePowerKw"] = 0d,
                ["reactivePowerKvar"] = 0d,
                ["name"] = "站用负载"
            }
        };

        /// <summary>
        /// 站用 SVG：并联在交流母线下侧，只做恒无功。全站一台。
        /// 开关机和无功设定在主接线卡片上，不写进组态参数。
        /// </summary>
        private static TopologyTemplate BuildSvg() => new()
        {
            Id = "svg",
            Name = "SVG",
            Category = "无功",
            Description = "静止无功发生器，并联在交流母线。正无功为容性发出。额定容量默认 10 Mvar，交流侧默认 35 kV，须与所接母线电压一致。全站只能放一台。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "ac_a", Label = "AC-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "acVoltage" },
                new() { Id = "ac_b", Label = "AC-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "acVoltage" },
                new() { Id = "ac_c", Label = "AC-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "acVoltage" }
            },
            Parameters =
            {
                new() { Key = "acVoltage", Label = "交流侧线电压", Type = "number", Unit = "V", Min = 100, Description = "接入母线电压等级，须与母线匹配" },
                new() { Key = "ratedCapacityKvar", Label = "额定容量", Type = "number", Unit = "kvar", Min = 1, Description = "运行时无功上限固定为此容量" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["acVoltage"] = 35000d,
                ["ratedCapacityKvar"] = 10000d,
                ["name"] = "SVG"
            }
        };

        /// <summary>
        /// 静态转换开关（含独立受保护负载）：两路输入在本模型中通过显式运行时母线选择接入，
        /// 不占画布连线端口，避免把 A/B 两个“独立电源分区”误画成普通母联或并联通路。
        /// </summary>
        private static TopologyTemplate BuildSts() => new()
        {
            Id = StsId,
            Name = "静态转换开关（STS）",
            Category = "开关",
            Description = "两路交流输入择一对独立受保护负载供电，先断后合。顶部 A 路三相端子接电源 A、B 路三相端子接电源 B；底部三相端子可直接接受保护负载，也可接一台专用保护母线再由母线下侧带多台负载。A 路 35 kV 接站用母线时自动按市电检测等值侧 BUS_35_MAINS 处理；B 路可直连 35 kV 柴发。旧工程仍兼容在属性中直接填写 A/B 母线 Id 和受保护负载参数。",
            IsVoltageSource = false,
            Ports =
            {
                // A 路输入（上侧左组三相）
                new() { Id = "a_in_a", Label = "A路-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.15 },
                new() { Id = "a_in_b", Label = "A路-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.28 },
                new() { Id = "a_in_c", Label = "A路-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.41 },
                // B 路输入（上侧右组三相）
                new() { Id = "b_in_a", Label = "B路-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.59 },
                new() { Id = "b_in_b", Label = "B路-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.72 },
                new() { Id = "b_in_c", Label = "B路-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.85 },
                // 受保护负载输出（下侧三相）
                new() { Id = "out_a", Label = "负载-A", Kind = "ac_phase", Phase = "A", Side = "bottom", Offset = 0.2 },
                new() { Id = "out_b", Label = "负载-B", Kind = "ac_phase", Phase = "B", Side = "bottom", Offset = 0.5 },
                new() { Id = "out_c", Label = "负载-C", Kind = "ac_phase", Phase = "C", Side = "bottom", Offset = 0.8 }
            },
            Parameters =
            {
                new() { Key = "name", Label = "名称", Type = "string" },
                new()
                {
                    Key = "voltageProfileId",
                    Label = "电压档案",
                    Type = "select",
                    Options = new()
                    {
                        new() { Value = "lv-690", Label = "690 V 低压" },
                        new() { Value = "mv-35k", Label = "35 kV 中压" },
                        new() { Value = "lv-380", Label = "380 V 低压（当前径向网络无对应母线）" },
                        new() { Value = "mv-10k", Label = "10 kV 中压（当前径向网络无对应母线）" }
                    },
                    Description = "必须与实际母线电压一致；当前树形运行时只支持 690 V 单元母线与 35 kV 站用母线"
                },
                new() { Key = "sourceABusId", Label = "A 路电源母线", Type = "bus_select", Description = "通常为市电；35 kV 柴发孤岛联动可选市电检测等值点 BUS_35_MAINS" },
                new() { Key = "sourceBBusId", Label = "B 路电源母线", Type = "bus_select", Description = "独立备用分区；典型为柴发孤岛时的 BUS_35（柴发类 B 依据实际孤岛状态和容量余量自动许可）" },
                new() { Key = "protectedLoadActivePowerKw", Label = "受保护负载有功", Type = "number", Unit = "kW", Min = 0, Description = "仅本 STS 下游消耗，不并站用负载" },
                new() { Key = "protectedLoadReactivePowerKvar", Label = "受保护负载无功", Type = "number", Unit = "kvar", Description = "正值与仿真无功约定一致" },
                new() { Key = "ratedCurrentA", Label = "额定电流", Type = "number", Unit = "A", Min = 1, Description = "单台 STS 的额定电流，用于计算导通损耗和输出电流参考" },
                new() { Key = "ratedConductionLossKw", Label = "额定电流导通损耗", Type = "number", Unit = "kW", Min = 0, Description = "0 表示不计算损耗；按实际电流平方比例折算" },
                new()
                {
                    Key = "preferredSource",
                    Label = "首选电源",
                    Type = "select",
                    Options = new()
                    {
                        new() { Value = "A", Label = "A 路" },
                        new() { Value = "B", Label = "B 路" }
                    }
                },
                new() { Key = "autoTransferEnabled", Label = "失格自动切换", Type = "boolean" },
                new() { Key = "autoRetransferEnabled", Label = "首选恢复自动回切", Type = "boolean", Description = "默认关闭；开启后仍需 B/A 区接载许可及延时满足" },
                new() { Key = "autoRetransferDelaySec", Label = "自动回切延时", Type = "number", Unit = "s", Min = 0 }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "STS",
                ["voltageProfileId"] = "mv-35k",
                ["sourceABusId"] = "",
                ["sourceBBusId"] = "",
                ["protectedLoadActivePowerKw"] = 0d,
                ["protectedLoadReactivePowerKvar"] = 0d,
                ["ratedCurrentA"] = 1000d,
                ["ratedConductionLossKw"] = 0d,
                ["preferredSource"] = "A",
                ["autoTransferEnabled"] = true,
                ["autoRetransferEnabled"] = false,
                ["autoRetransferDelaySec"] = 30d
            }
        };

        /// <summary>
        /// EMU 储能单元（虚拟）：无图形、无端口，作为 PCS / 断路器 / 电表的归属容器；
        /// 设备通过 emuId 参数下拉框归入。单元变参数属单元级，在此配置。
        /// </summary>
        private static TopologyTemplate BuildEmu() => new()
        {
            Id = "emu",
            Name = "EMU 储能单元",
            Category = "储能",
            Description = "虚拟储能单元：拖入后画布不显示图形，在左侧「EMU 储能单元」列表中管理；PCS 变流器支路、断路器、电表通过其「所属 EMU 储能单元」下拉框归入本单元（断路器/电表各至多 1 台）。",
            IsVoltageSource = false,
            IsVirtual = true,
            Parameters =
            {
                new() { Key = "unitXfPrimaryV", Label = "单元变一次电压", Type = "number", Unit = "V" },
                new() { Key = "unitXfSecondaryV", Label = "单元变二次电压", Type = "number", Unit = "V" },
                new() { Key = "unitXfRatedKva", Label = "单元变额定容量", Type = "number", Unit = "kVA", Min = 1 },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["unitXfPrimaryV"] = 35000d,
                ["unitXfSecondaryV"] = 690d,
                ["unitXfRatedKva"] = 6300d,
                ["name"] = "EMU储能单元"
            }
        };

        /// <summary>
        /// EMU 分组（虚拟）：EMU 内的协议分层容器（EMU → group → PCS 支路），
        /// 无图形、无端口；设备通过 groupId 参数归入。纯协议聚合，不影响电气接线。
        /// </summary>
        private static TopologyTemplate BuildEmuGroup() => new()
        {
            Id = "emu_group",
            Name = "EMU 分组",
            Category = "储能",
            Description = "EMU 内 PCS 组（虚拟）：拖入后画布不显示图形，在左侧「EMU 储能单元」列表中管理；PCS 变流器支路、断路器、电表通过其「所属 EMU 分组」下拉框归入本组（组级断路器至多 1 台，电表可多台）。",
            IsVoltageSource = false,
            IsVirtual = true,
            Parameters =
            {
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "本分组归属的 EMU 储能单元" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "EMU分组"
            }
        };

        /// <summary>
        /// PCS 变流器支路：一台 PCS 由两条支路组成；本节点是一条支路。
        /// 上三相 AC 接集电母线，下正/负 DC 接 BMS（或直流母线）；通过 emuId 归入 EMU。
        /// </summary>
        private static TopologyTemplate BuildPcs() => new()
        {
            Id = "pcs",
            Name = "PCS 变流器支路",
            Category = "储能",
            Description = "PCS 的一条变流器支路（两条支路组成一台 PCS）：上三相 AC 接入 35kV 集电母线，下正/负两路 DC 接 BMS 电池堆（可经直流母线）；在参数中选择所属 EMU 储能单元。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "ac_a", Label = "AC-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "acVoltage" },
                new() { Id = "ac_b", Label = "AC-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "acVoltage" },
                new() { Id = "ac_c", Label = "AC-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "acVoltage" },
                new() { Id = "dc_pos", Label = "DC+", Kind = "dc_pos", Side = "bottom", Offset = 0.35 },
                new() { Id = "dc_neg", Label = "DC−", Kind = "dc_neg", Side = "bottom", Offset = 0.65 }
            },
            Parameters =
            {
                new() { Key = "emuId", Label = "所属 EMU 储能单元", Type = "emu_select", Description = "选择后本支路归入该 EMU 虚拟单元" },
                new() { Key = "groupId", Label = "所属 EMU 分组", Type = "group_select", Description = "可选；选择后本 PCS 支路归入该 PCS 组（须先选所属 EMU；未选时支路直挂 EMU）" },
                new() { Key = "acVoltage", Label = "交流侧线电压", Type = "number", Unit = "V", Min = 100, Description = "接入 AC 母线侧额定，默认 35kV" },
                new() { Key = "allowGridForming", Label = "允许在 STS 保护母线侧构网", Type = "boolean", Description = "仅当本 PCS 接在 STS 专用受保护输出母线上时生效；外部输入全部失电且 SOC 可用时转为 V/f 建压" },
                new() { Key = "pcsRatedPowerKw", Label = "PCS 额定功率", Type = "number", Unit = "kW" },
                new() { Key = "pcsMaxPowerKw", Label = "PCS 最大功率", Type = "number", Unit = "kW" },
                new() { Key = "maxCurrent", Label = "交流最大电流", Type = "number", Unit = "A", Min = 0, Description = "0 表示按最大功率/额定交流电压自动估算" },
                new() { Key = "pcsEfficiency", Label = "PCS 效率", Type = "number", Min = 0.5, Max = 1 },
                new() { Key = "dcVoltageMin", Label = "直流电压下限", Type = "number", Unit = "V" },
                new() { Key = "dcVoltageMax", Label = "直流电压上限", Type = "number", Unit = "V" },
                new() { Key = "acVoltageMin", Label = "交流侧电压下限", Type = "number", Unit = "V", Min = 0, Description = "低于该值置电网欠压异常；0 表示不启用" },
                new() { Key = "acVoltageMax", Label = "交流侧电压上限", Type = "number", Unit = "V", Min = 0, Description = "高于该值置电网过压异常；0 表示不启用" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["acVoltage"] = 35000d,
                ["allowGridForming"] = true,
                ["pcsRatedPowerKw"] = 1725d,
                ["pcsMaxPowerKw"] = 1897.5d,
                ["maxCurrent"] = 0d,
                ["pcsEfficiency"] = 0.99d,
                ["dcVoltageMin"] = 1000d,
                ["dcVoltageMax"] = 1500d,
                ["acVoltageMin"] = 0d,
                ["acVoltageMax"] = 0d,
                ["name"] = "PCS变流器支路"
            }
        };

        /// <summary>
        /// 光伏单元：30 块组件串联为一簇 × 16 簇为单台逆变器；
        /// 一台 35kV/690V 箱变下挂 4 台 320 kW 单向逆变器。
        /// </summary>
        private static TopologyTemplate BuildPvUnit() => new()
        {
            Id = "pv_unit",
            Name = "光伏单元",
            Category = "光伏",
            Description = "内部简化为：单台逆变器 30 块 TSM-NEG21C.20Q 串联为一簇 × 16 簇、320 kW / 690 V 只放电；一台 35kV/690V 1280 kVA 箱变下挂 4 台逆变器。上方三相交流接入 35kV 集电母线。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "ac_a", Label = "AC-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "acVoltage" },
                new() { Id = "ac_b", Label = "AC-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "acVoltage" },
                new() { Id = "ac_c", Label = "AC-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "acVoltage" }
            },
            Parameters =
            {
                new() { Key = "acVoltage", Label = "交流侧线电压", Type = "number", Unit = "V", Min = 100, Description = "接入 AC 母线侧额定，默认 35kV（箱变高压侧）" },
                new() { Key = "unitXfPrimaryV", Label = "箱变一次电压", Type = "number", Unit = "V" },
                new() { Key = "unitXfSecondaryV", Label = "箱变二次电压", Type = "number", Unit = "V", Description = "逆变器交流侧，默认 690 V（与储能 PCS 相同）" },
                new() { Key = "unitXfRatedKva", Label = "箱变额定容量", Type = "number", Unit = "kVA", Min = 1, Description = "默认 4×320 kW = 1280 kVA" },
                new() { Key = "unitXfNoLoadLossW", Label = "箱变空载损耗", Type = "number", Unit = "W", Min = 0, Description = "单耳 35kV/690V，对齐储能单元变默认 100 W" },
                new() { Key = "unitXfLoadLossW", Label = "箱变负载损耗", Type = "number", Unit = "W", Min = 0, Description = "对齐储能单元变默认 200 W" },
                new() { Key = "unitXfImpedancePercent", Label = "箱变短路阻抗", Type = "number", Unit = "%", Min = 0, Description = "对齐储能单元变默认 5%，本期不参与压降" },
                new() { Key = "unitXfNoLoadCurrentPercent", Label = "箱变空载电流", Type = "number", Unit = "%", Min = 0, Description = "对齐储能单元变默认 2%，并网时不注入励磁无功" },
                new() { Key = "moduleModel", Label = "组件型号", Type = "string" },
                new() { Key = "operatingYears", Label = "投运年限", Type = "number", Unit = "年", Min = 0, Description = "0 为新产品；满 1 年后按组件首年/逐年衰减缩放电流" },
                new() { Key = "groundAlbedo", Label = "地面反照率", Type = "number", Min = 0, Max = 1, Description = "方阵 A/B 反照率初值；0 关闭双面增益。G_rear = 反照率 × 平面辐照" },
                new() { Key = "modulesPerString", Label = "每簇串联块数", Type = "number", Min = 1 },
                new() { Key = "stringCount", Label = "单台逆变器簇数", Type = "number", Min = 1 },
                new() { Key = "inverterCount", Label = "箱变下逆变器台数", Type = "number", Min = 1, Description = "同一台 35kV/690V 箱变低压侧并联的单向逆变器数量" },
                new() { Key = "inverterRatedPowerKw", Label = "单台逆变器额定功率", Type = "number", Unit = "kW", Min = 1 },
                new() { Key = "inverterMaxPowerKw", Label = "单台逆变器最大功率", Type = "number", Unit = "kW", Min = 1 },
                new() { Key = "inverterEfficiency", Label = "逆变器效率", Type = "number", Min = 0.5, Max = 1 },
                new() { Key = "inverterAcVoltage", Label = "逆变器交流线电压", Type = "number", Unit = "V", Min = 100 },
                new() { Key = "dcVoltageMin", Label = "直流电压下限", Type = "number", Unit = "V" },
                new() { Key = "dcVoltageMax", Label = "直流电压上限", Type = "number", Unit = "V" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["acVoltage"] = 35000d,
                ["unitXfPrimaryV"] = 35000d,
                ["unitXfSecondaryV"] = 690d,
                ["unitXfRatedKva"] = 1280d,
                ["unitXfNoLoadLossW"] = 100d,
                ["unitXfLoadLossW"] = 200d,
                ["unitXfImpedancePercent"] = 5d,
                ["unitXfNoLoadCurrentPercent"] = 2d,
                ["moduleModel"] = EssDeviceSimModel.Pv.TrinaPvModuleCatalog.Neg21c20qModel,
                ["operatingYears"] = 0d,
                ["groundAlbedo"] = 0d,
                ["modulesPerString"] = 30d,
                ["stringCount"] = 16d,
                ["inverterCount"] = 4d,
                ["inverterRatedPowerKw"] = 320d,
                ["inverterMaxPowerKw"] = 352d,
                ["inverterEfficiency"] = 0.99d,
                ["inverterAcVoltage"] = 690d,
                ["dcVoltageMin"] = 500d,
                ["dcVoltageMax"] = 1500d
            }
        };

        /// <summary>
        /// 光伏单元（虚拟）：无图形、无端口。箱变是画布上绑定本单元的变压器。
        /// 光伏 PCS 支路通过 pvuId 归入，每条支路直流口直连一个方阵。
        /// </summary>
        private static TopologyTemplate BuildPvu() => new()
        {
            Id = "pvu",
            Name = "光伏单元",
            Category = "光伏",
            Description = "虚拟光伏单元：拖入后画布不显示图形，在左侧「光伏单元」列表中管理。箱变是画布上的变压器，在变压器上选择所属光伏单元。光伏 PCS 支路通过「所属光伏单元」归入，交流侧 690 V 接到该变压器的低压母线。",
            IsVoltageSource = false,
            IsVirtual = true,
            Parameters =
            {
                new() { Key = "name", Label = "名称", Type = "string" },
                new()
                {
                    Key = "unitNumber",
                    Label = "编号",
                    Type = "number",
                    Min = 1,
                    Description = "决定端口先后。编号 1 占用最小端口（Logger 默认 1801，低压电表默认 1901），编号越大端口越大。端口连续分配，编号 1、2、4 对应 1801、1802、1803。留空时按单元节点从上到下、从左到右。相同编号仍按这个位置次序。"
                }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "光伏单元"
            }
        };

        /// <summary>
        /// 光伏 PCS 支路：上三相 AC 为 690 V，接下方箱变低压母线；下正/负 DC 直连一个光伏方阵。
        /// </summary>
        private static TopologyTemplate BuildPvPcs() => new()
        {
            Id = "pv_pcs",
            Name = "光伏 PCS 支路",
            Category = "光伏",
            Description = "光伏 PCS 的一条支路：交流出口为 690 V，接到本单元箱变的低压母线；下正/负 DC 直连一个光伏方阵。只放电，直流侧不经直流母线，也不接 BMS。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "ac_a", Label = "AC-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "acVoltage" },
                new() { Id = "ac_b", Label = "AC-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "acVoltage" },
                new() { Id = "ac_c", Label = "AC-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "acVoltage" },
                new() { Id = "dc_pos", Label = "DC+", Kind = "dc_pos", Side = "bottom", Offset = 0.35 },
                new() { Id = "dc_neg", Label = "DC−", Kind = "dc_neg", Side = "bottom", Offset = 0.65 }
            },
            Parameters =
            {
                new() { Key = "pvuId", Label = "所属光伏单元", Type = "pvu_select", Description = "选择后本支路归入该光伏单元" },
                new() { Key = "acVoltage", Label = "交流侧线电压", Type = "number", Unit = "V", Min = 100, Description = "逆变器交流出口，默认 690 V，须与所接低压母线一致" },
                new() { Key = "pcsRatedPowerKw", Label = "额定功率", Type = "number", Unit = "kW", Min = 1 },
                new() { Key = "pcsMaxPowerKw", Label = "最大功率", Type = "number", Unit = "kW", Min = 1 },
                new() { Key = "pcsEfficiency", Label = "效率", Type = "number", Min = 0.5, Max = 1 },
                new() { Key = "dcVoltageMin", Label = "直流电压下限", Type = "number", Unit = "V" },
                new() { Key = "dcVoltageMax", Label = "直流电压上限", Type = "number", Unit = "V" },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["acVoltage"] = 690d,
                ["pcsRatedPowerKw"] = 320d,
                ["pcsMaxPowerKw"] = 352d,
                ["pcsEfficiency"] = 0.99d,
                ["dcVoltageMin"] = 500d,
                ["dcVoltageMax"] = 1500d,
                ["name"] = "光伏PCS支路"
            }
        };

        /// <summary>光伏方阵：直流源，正/负口接对应光伏 PCS 支路。</summary>
        private static TopologyTemplate BuildPvArray() => new()
        {
            Id = "pv_array",
            Name = "光伏方阵",
            Category = "光伏",
            Description = "一条光伏 PCS 支路的直流源。默认 16 串 × 30 块 TSM-NEG21C.20Q。上方正/负两路 DC 直连光伏 PCS，不经直流母线。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "dc_pos", Label = "DC+", Kind = "dc_pos", Side = "top", Offset = 0.35 },
                new() { Id = "dc_neg", Label = "DC−", Kind = "dc_neg", Side = "top", Offset = 0.65 }
            },
            Parameters =
            {
                new() { Key = "name", Label = "名称", Type = "string" },
                new() { Key = "moduleModel", Label = "组件型号", Type = "string" },
                new() { Key = "operatingYears", Label = "投运年限", Type = "number", Unit = "年", Min = 0 },
                new() { Key = "groundAlbedo", Label = "地面反照率", Type = "number", Min = 0, Max = 1 },
                new() { Key = "modulesPerString", Label = "每串串联块数", Type = "number", Min = 1 },
                new() { Key = "stringCount", Label = "串数", Type = "number", Min = 1 }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "光伏方阵",
                ["moduleModel"] = EssDeviceSimModel.Pv.TrinaPvModuleCatalog.Neg21c20qModel,
                ["operatingYears"] = 0d,
                ["groundAlbedo"] = 0d,
                ["modulesPerString"] = 30d,
                ["stringCount"] = 16d
            }
        };

        /// <summary>
        /// 单台 35 kV 并网柴发：AC 三相出口直接接 35 kV 母线（机组出口断路器在模型内部）。
        /// 首版仅作并网 PQ 发电注入，不是构网电压源，也不参与组态多源校验。
        /// </summary>
        private static TopologyTemplate BuildDieselGenerator() => new()
        {
            Id = DieselGeneratorId,
            Name = "柴发机组（35 kV 并网）",
            Category = "电源",
            Description = "单台 35 kV 柴发，AC 三相出口接站用 35 kV 母线，或按相直连 35 kV STS 的 B 路输入。默认并网 PQ 发电；启用失电转孤岛后可在主断隔离时建立 V/f 带载，不自动启机。工程最多放置一台。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "ac_a", Label = "AC-A", Kind = "ac_phase", Phase = "A", Side = "top", Offset = 0.2, VoltageParam = "acNominalLineVoltageV" },
                new() { Id = "ac_b", Label = "AC-B", Kind = "ac_phase", Phase = "B", Side = "top", Offset = 0.5, VoltageParam = "acNominalLineVoltageV" },
                new() { Id = "ac_c", Label = "AC-C", Kind = "ac_phase", Phase = "C", Side = "top", Offset = 0.8, VoltageParam = "acNominalLineVoltageV" }
            },
            Parameters =
            {
                new() { Key = "name", Label = "名称", Type = "string" },
                new() { Key = "acNominalLineVoltageV", Label = "额定交流线电压", Type = "number", Unit = "V", Min = 100, Description = "首版只支持 35 kV 电压等级：接站用 BUS_35 或 35 kV STS B 路输入，默认 35000 V" },
                new() { Key = "frequencyNominalHz", Label = "额定频率", Type = "number", Unit = "Hz", Min = 40, Max = 65 },
                new() { Key = "ratedPowerKw", Label = "额定有功功率", Type = "number", Unit = "kW", Min = 1 },
                new() { Key = "ratedPowerFactor", Label = "额定功率因数", Type = "number", Min = 0.1, Max = 1, Description = "决定视在容量 Sn = 额定有功 / 功率因数" },
                new() { Key = "minActivePowerKw", Label = "最小并网有功", Type = "number", Unit = "kW", Min = 0, Description = "0 允许空载并网；正数时并网有功不低于该值" },
                new() { Key = "maxActivePowerKw", Label = "最大有功上限", Type = "number", Unit = "kW", Min = 0, Description = "0 表示等于额定有功；最终仍受视在功率约束" },
                new() { Key = "rampKwPerSec", Label = "并网有功速率", Type = "number", Unit = "kW/s", Min = 0, Description = "0 为无爬坡阶跃；默认 200 kW/s" },
                new() { Key = "startDelaySec", Label = "起动延时", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "startTimeoutSec", Label = "起动超时", Type = "number", Unit = "s", Min = 0, Description = "仅用于起动阶段异常；≤0 关闭" },
                new() { Key = "warmupSec", Label = "暖机稳频稳压时间", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "syncVoltageTolerancePercent", Label = "同期电压允许偏差", Type = "number", Unit = "%", Min = 0 },
                new() { Key = "syncFrequencyToleranceHz", Label = "同期频率允许偏差", Type = "number", Unit = "Hz", Min = 0 },
                new() { Key = "syncPhaseAngleToleranceDeg", Label = "同期相角允许偏差", Type = "number", Unit = "°", Min = 0, Max = 180, Description = "转子与电网最短相角差进入该范围才允许合闸" },
                new() { Key = "syncSlipHz", Label = "同期最大滑差", Type = "number", Unit = "Hz", Min = 0, Description = "自动同期调频相对母线频率的最大修正量" },
                new() { Key = "syncPhasePullHzPerDeg", Label = "相角牵引增益", Type = "number", Unit = "Hz/°", Min = 0, Description = "相角差每度对应的调速修正；与最大滑差共同限幅" },
                new() { Key = "initialPhaseAngleDeg", Label = "初始相角偏移", Type = "number", Unit = "°", Description = "仅测试/同期用；起动时转子相对电网的初始相角，0 为对齐" },
                new() { Key = "syncConfirmSec", Label = "同期条件确认时间", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "syncTimeoutSec", Label = "同期等待超时", Type = "number", Unit = "s", Min = 0, Description = "≤0 关闭" },
                new() { Key = "unloadSec", Label = "停机减载时间", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "cooldownSec", Label = "停机冷却时间", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "reversePowerAlarmThresholdKw", Label = "逆功率告警阈值", Type = "number", Unit = "kW", Min = 0 },
                new() { Key = "enableIslandMode", Label = "允许失电转孤岛", Type = "boolean", Description = "主断已分且失电确认后自动建压带孤岛负荷；仍需先手动启动柴发，不自动启停" },
                new() { Key = "islandLossConfirmSec", Label = "失电确认延时", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "islandVoltageRampSec", Label = "孤岛建压时间", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "islandVoltageMinPu", Label = "孤岛建压电压下限", Type = "number", Unit = "pu", Min = 0.1, Max = 1 },
                new() { Key = "islandVoltageMaxPu", Label = "孤岛建压电压上限", Type = "number", Unit = "pu", Min = 1, Max = 2 },
                new() { Key = "islandFrequencyMinHz", Label = "孤岛建压频率下限", Type = "number", Unit = "Hz", Min = 1 },
                new() { Key = "islandFrequencyMaxHz", Label = "孤岛建压频率上限", Type = "number", Unit = "Hz", Min = 1 },
                new() { Key = "islandBuildConfirmSec", Label = "孤岛建压确认", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "islandLoadPickupDelaySec", Label = "孤岛负荷首投延时", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "islandLoadPickupIntervalSec", Label = "孤岛负荷投入间隔", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "gridRestoreVoltageMinPu", Label = "市电恢复电压下限", Type = "number", Unit = "pu", Min = 0.1, Max = 1.5 },
                new() { Key = "gridRestoreVoltageMaxPu", Label = "市电恢复电压上限", Type = "number", Unit = "pu", Min = 0.1, Max = 2 },
                new() { Key = "gridRestoreFrequencyMinHz", Label = "市电恢复频率下限", Type = "number", Unit = "Hz", Min = 1 },
                new() { Key = "gridRestoreFrequencyMaxHz", Label = "市电恢复频率上限", Type = "number", Unit = "Hz", Min = 1 },
                new() { Key = "gridRestoreConfirmSec", Label = "市电恢复确认延时", Type = "number", Unit = "s", Min = 0 },
                new() { Key = "autoReconnectOnGridRestore", Label = "满足条件自动回并主断", Type = "boolean", Description = "默认关闭；关闭时页面/命令在同期合格后手动请求回并。仍不自动停机" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "柴发1",
                ["acNominalLineVoltageV"] = 35000d,
                ["frequencyNominalHz"] = 50d,
                ["ratedPowerKw"] = 1000d,
                ["ratedPowerFactor"] = 0.8d,
                ["minActivePowerKw"] = 0d,
                ["maxActivePowerKw"] = 0d,
                ["rampKwPerSec"] = 200d,
                ["startDelaySec"] = 10d,
                ["startTimeoutSec"] = 15d,
                ["warmupSec"] = 30d,
                ["syncVoltageTolerancePercent"] = 5d,
                ["syncFrequencyToleranceHz"] = 0.2d,
                ["syncPhaseAngleToleranceDeg"] = 10d,
                ["syncSlipHz"] = 0.5d,
                ["syncPhasePullHzPerDeg"] = 0.05d,
                ["initialPhaseAngleDeg"] = 0d,
                ["syncConfirmSec"] = 1d,
                ["syncTimeoutSec"] = 15d,
                ["unloadSec"] = 30d,
                ["cooldownSec"] = 60d,
                ["reversePowerAlarmThresholdKw"] = 10d,
                ["enableIslandMode"] = false,
                ["islandLossConfirmSec"] = 0.5d,
                ["islandVoltageRampSec"] = 1d,
                ["islandVoltageMinPu"] = 0.95d,
                ["islandVoltageMaxPu"] = 1.05d,
                ["islandFrequencyMinHz"] = 49.5d,
                ["islandFrequencyMaxHz"] = 50.5d,
                ["islandBuildConfirmSec"] = 0.2d,
                ["islandLoadPickupDelaySec"] = 1d,
                ["islandLoadPickupIntervalSec"] = 0.5d,
                ["gridRestoreVoltageMinPu"] = 0.9d,
                ["gridRestoreVoltageMaxPu"] = 1.1d,
                ["gridRestoreFrequencyMinHz"] = 49.5d,
                ["gridRestoreFrequencyMaxHz"] = 50.5d,
                ["gridRestoreConfirmSec"] = 5d,
                ["autoReconnectOnGridRestore"] = false
            }
        };

        private static TopologyTemplate BuildBms() => new()
        {
            Id = "bms",
            Name = "BMS 电池堆",
            Category = "储能",
            Description = "电池堆模型：电芯→Pack→簇→堆。电芯的 OCV/容量/内阻/热特性由「电芯模型」统一选择；本模板的电芯电压/容量仅在未选模型时兜底。上方正/负两路 DC 拐角。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "dc_pos", Label = "DC+", Kind = "dc_pos", Side = "top", Offset = 0.35 },
                new() { Id = "dc_neg", Label = "DC−", Kind = "dc_neg", Side = "top", Offset = 0.65 }
            },
            Parameters =
            {
                new() { Key = "name", Label = "名称", Type = "string" },
                new() { Key = "clusterCount", Label = "簇数", Type = "number", Min = 1 },
                new() { Key = "packCount", Label = "每簇 Pack 数", Type = "number", Min = 1 },
                new() { Key = "cellSeriesCount", Label = "Pack 串联电芯数", Type = "number", Min = 1 },
                new() { Key = "cellParallelCount", Label = "并联数", Type = "number", Min = 1 },
                new() { Key = "cellNominalVoltage", Label = "电芯标称电压（兜底）", Type = "number", Unit = "V", Description = "选中电芯模型后以模型为准" },
                new() { Key = "cellNominalCapacity", Label = "电芯标称容量（兜底）", Type = "number", Unit = "Ah", Description = "选中电芯模型后以模型为准" },
                new() { Key = "cellInitialSoc", Label = "初始 SOC", Type = "number", Min = 0, Max = 1 },
                new() { Key = "rackInternalResistance", Label = "堆内阻", Type = "number", Unit = "Ω" },
                new() { Key = "packInternalResistance", Label = "Pack 内阻", Type = "number", Unit = "Ω" },
                new() { Key = "clusterInternalResistance", Label = "簇内阻", Type = "number", Unit = "Ω" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["name"] = "BMS",
                ["clusterCount"] = 12d,
                ["packCount"] = 4d,
                ["cellSeriesCount"] = 104d,
                ["cellParallelCount"] = 1d,
                ["cellNominalVoltage"] = 3.2d,
                ["cellNominalCapacity"] = 314d,
                ["cellInitialSoc"] = 0.5d,
                ["rackInternalResistance"] = 0.02d,
                ["packInternalResistance"] = 0.05d,
                ["clusterInternalResistance"] = 0.1d
            }
        };

        private static TopologyTemplate BuildDcBus() => new()
        {
            Id = "dc_bus",
            Name = "直流母线",
            Category = "母线",
            Description = "直流母线：上下各一对正/负拐角，同极性可挂多台设备；正极只能接正极，负极只能接负极。",
            IsVoltageSource = false,
            Ports =
            {
                new() { Id = "pos_t", Label = "+", Kind = "dc_pos", Side = "top", Offset = 0.35 },
                new() { Id = "neg_t", Label = "−", Kind = "dc_neg", Side = "top", Offset = 0.65 },
                new() { Id = "pos_b", Label = "+", Kind = "dc_pos", Side = "bottom", Offset = 0.35 },
                new() { Id = "neg_b", Label = "−", Kind = "dc_neg", Side = "bottom", Offset = 0.65 }
            },
            Parameters =
            {
                new() { Key = "nominalVoltage", Label = "标称直流电压", Type = "number", Unit = "V", Min = 0 },
                new() { Key = "name", Label = "名称", Type = "string" }
            },
            DefaultParameters = new Dictionary<string, object?>
            {
                ["nominalVoltage"] = 1200d,
                ["name"] = "DC母线"
            }
        };
    }
}
