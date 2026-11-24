using EssSimulator.DataExchange.Adapters;

namespace EssSimulator.DataExchange.Plugins
{
    /// <summary>
    /// TRINA 中压协议 EMU 故障/警告字组字插件。
    /// 协议位定义来自特定 PCS 厂家，与仿真模型 PcsData 的故障布尔量语义不同且不完全覆盖；
    /// 本插件维护「协议位 → 仿真故障」映射清单（即点位所需故障与仿真存在故障的交集），
    /// 按位 OR 组合成寄存器值，仿真不支持的位恒为 0。
    /// 点表标记格式：model=plugin|arg1=&lt;字键&gt;|arg2=&lt;设备根路径&gt;（如 emu1.PcsList[0]）。
    /// </summary>
    public sealed class TrinaEmuFaultWordPlugin : ITelemetryPlugin
    {
        private readonly BitWordPlugin _bitWords;

        public TrinaEmuFaultWordPlugin() : this(BitWordProfileCatalog.Load())
        {
        }

        public TrinaEmuFaultWordPlugin(IReadOnlyDictionary<string, BitWordProfile> profiles)
        {
            _bitWords = new BitWordPlugin(profiles);
        }

        /// <summary>系统故障总字键：遍历所有机组全部 PCS 模块，任一告警汇总非零即输出 1。</summary>
        public const string SystemFaultSummaryKey = "SystemFaultSummary";

        /// <summary>系统总状态（精简版）字键：聚合全部 PCS 模块运行状态，输出 1停机/3运行中/5故障/6告警。</summary>
        public const string SystemRunStateSummaryKey = "SystemRunStateSummary";

        /// <summary>单元 PCS 总数字键：deviceRoot 单元（如 emu1）PcsList 台数。</summary>
        public const string UnitPcsTotalCountKey = "UnitPcsTotalCount";

        /// <summary>单元运行 PCS 台数字键：OperationStatus 2/4/5（待机/充电/放电）计入运行。</summary>
        public const string UnitPcsRunningCountKey = "UnitPcsRunningCount";

        /// <summary>单元告警 PCS 台数字键：非故障且告警汇总 1/2 任一非零。</summary>
        public const string UnitPcsAlarmCountKey = "UnitPcsAlarmCount";

        /// <summary>单元故障 PCS 台数字键：OperationStatus=6（故障）。</summary>
        public const string UnitPcsFaultCountKey = "UnitPcsFaultCount";

        /// <summary>单元黑启动状态字键：单元内全部 PCS 模块 BlackStartEnabled 均为真才输出 1。</summary>
        public const string UnitBlackStartStatusKey = "UnitBlackStartStatus";

        private static readonly HashSet<string> UnitCountKeys = new(StringComparer.Ordinal)
        {
            UnitPcsTotalCountKey, UnitPcsRunningCountKey, UnitPcsAlarmCountKey, UnitPcsFaultCountKey
        };

        public bool CanHandle(string wordKey) =>
            wordKey == SystemFaultSummaryKey || wordKey == SystemRunStateSummaryKey ||
            wordKey == UnitBlackStartStatusKey || UnitCountKeys.Contains(wordKey) ||
            _bitWords.CanHandle(wordKey);

        public object? Compute(string wordKey, string deviceRoot, ISimulationDataAdapter simulation)
        {
            if (wordKey == SystemFaultSummaryKey)
                return ComputeSystemFaultSummary(deviceRoot, simulation);
            if (wordKey == SystemRunStateSummaryKey)
                return ComputeSystemRunStateSummary(deviceRoot, simulation);
            if (UnitCountKeys.Contains(wordKey))
                return ComputeUnitPcsCount(wordKey, deviceRoot, simulation);
            if (wordKey == UnitBlackStartStatusKey)
                return ComputeUnitBlackStartStatus(deviceRoot, simulation);

            return _bitWords.Compute(wordKey, deviceRoot, simulation);
        }

        /// <summary>
        /// 系统故障总：deviceRoot 形如 emu1，去掉尾部编号得到机组前缀，
        /// 自 1 起逐台探测机组，对每台机组 PcsList 中全部模块读取
        /// AlarmSummary1/AlarmSummary2，任一非零即判故障（1），否则 0。
        /// </summary>
        private static int ComputeSystemFaultSummary(string deviceRoot, ISimulationDataAdapter simulation)
        {
            string prefix = (deviceRoot ?? string.Empty).TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (prefix.Length == 0 || prefix == deviceRoot)
                return 0;

            for (int unit = 1; unit <= 32; unit++)
            {
                string unitRoot = $"{prefix}{unit}";
                if (!TryReadInt(simulation, $"{unitRoot}.PcsList.Count", out int moduleCount))
                    break; // 首个缺失机组即停止探测（机组编号连续）

                for (int m = 0; m < moduleCount; m++)
                {
                    if (TryReadInt(simulation, $"{unitRoot}.PcsList[{m}].AlarmSummary1", out int summary1) && summary1 != 0)
                        return 1;
                    if (TryReadInt(simulation, $"{unitRoot}.PcsList[{m}].AlarmSummary2", out int summary2) && summary2 != 0)
                        return 1;
                }
            }

            return 0;
        }

        /// <summary>
        /// 系统总状态（精简版）：逐台探测机组并遍历全部模块，读取 OperationStatus 与
        /// AlarmSummary1/2。优先级：任一模块故障(OperationStatus=6)→5；否则任一告警
        /// 汇总非零→6；否则任一运行中(待机/充电/放电)→3；全停机→1。
        /// 仿真无启动暂态，不输出 2；待机按运行中处理。
        /// </summary>
        private static int ComputeSystemRunStateSummary(string deviceRoot, ISimulationDataAdapter simulation)
        {
            string prefix = (deviceRoot ?? string.Empty).TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (prefix.Length == 0 || prefix == deviceRoot)
                return 1;

            bool anyFault = false, anyAlarm = false, anyRunning = false;
            for (int unit = 1; unit <= 32; unit++)
            {
                string unitRoot = $"{prefix}{unit}";
                if (!TryReadInt(simulation, $"{unitRoot}.PcsList.Count", out int moduleCount))
                    break; // 首个缺失机组即停止探测（机组编号连续）

                for (int m = 0; m < moduleCount; m++)
                {
                    string moduleRoot = $"{unitRoot}.PcsList[{m}]";
                    if (TryReadInt(simulation, $"{moduleRoot}.OperationStatus", out int status))
                    {
                        if (status == 6)
                            anyFault = true;
                        else if (status is 2 or 4 or 5)
                            anyRunning = true;
                    }

                    if ((TryReadInt(simulation, $"{moduleRoot}.AlarmSummary1", out int summary1) && summary1 != 0)
                        || (TryReadInt(simulation, $"{moduleRoot}.AlarmSummary2", out int summary2) && summary2 != 0))
                        anyAlarm = true;
                }
            }

            return anyFault ? 5 : anyAlarm ? 6 : anyRunning ? 3 : 1;
        }

        /// <summary>
        /// 单元 PCS 台数统计：deviceRoot 为单个机组根路径（如 emuDeviceId 替换后的 emu1），
        /// 总数=PcsList 台数；运行=OperationStatus 2/4/5（待机按运行）；
        /// 故障=OperationStatus=6；告警=非故障且告警汇总 1/2 任一非零。
        /// </summary>
        private static int ComputeUnitPcsCount(string wordKey, string deviceRoot, ISimulationDataAdapter simulation)
        {
            if (!TryReadInt(simulation, $"{deviceRoot}.PcsList.Count", out int count))
                return 0;
            if (wordKey == UnitPcsTotalCountKey)
                return count;

            int matched = 0;
            for (int m = 0; m < count; m++)
            {
                string moduleRoot = $"{deviceRoot}.PcsList[{m}]";
                TryReadInt(simulation, $"{moduleRoot}.OperationStatus", out int status);
                TryReadInt(simulation, $"{moduleRoot}.AlarmSummary1", out int summary1);
                TryReadInt(simulation, $"{moduleRoot}.AlarmSummary2", out int summary2);

                bool fault = status == 6;
                bool running = status is 2 or 4 or 5;
                bool alarm = !fault && (summary1 != 0 || summary2 != 0);

                bool hit = wordKey switch
                {
                    UnitPcsRunningCountKey => running,
                    UnitPcsFaultCountKey => fault,
                    UnitPcsAlarmCountKey => alarm,
                    _ => false
                };
                if (hit)
                    matched++;
            }

            return matched;
        }

        /// <summary>
        /// 单元黑启动状态：读取单元内全部 PCS 模块 BlackStartEnabled，
        /// 台数为 0 或任一模块未开启输出 0，全部开启才输出 1。
        /// </summary>
        private static int ComputeUnitBlackStartStatus(string deviceRoot, ISimulationDataAdapter simulation)
        {
            if (!TryReadInt(simulation, $"{deviceRoot}.PcsList.Count", out int count) || count == 0)
                return 0;

            for (int m = 0; m < count; m++)
            {
                if (!ReadBool(simulation, $"{deviceRoot}.PcsList[{m}].BlackStartEnabled"))
                    return 0;
            }

            return 1;
        }

        /// <summary>读取整型遥测量；路径不存在/类型不符/异常均返回 false。</summary>
        private static bool TryReadInt(ISimulationDataAdapter simulation, string path, out int value)
        {
            value = 0;
            try
            {
                object? raw = simulation.Read(path);
                if (raw is not IConvertible convertible)
                    return false;
                value = Convert.ToInt32(convertible);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>读取仿真布尔量；路径不存在/类型不符/异常均视为 false（协议位输出 0）。</summary>
        private static bool ReadBool(ISimulationDataAdapter simulation, string path)
        {
            try
            {
                return simulation.Read(path) switch
                {
                    bool b => b,
                    _ => false
                };
            }
            catch
            {
                return false;
            }
        }
    }
}
