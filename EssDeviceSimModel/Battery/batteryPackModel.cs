using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel
{
    // 模组配置
    public class PackConfiguration
    {
        public int SeriesCount { get; set; }    // 串联电芯数量
        public int ParallelCount { get; set; }  // 并联电芯数量
        public double NominalVoltage { get; set; } // 单芯额定电压(V)
        public double NominalCapacity { get; set; } // 单芯额定容量(Ah)
        public double InitialSoc { get; set; } = 0.5; // 电芯初始SOC(0-1)，建模时精确使用
        /// <summary>已废弃：初始 SOC 不再施加随机扰动，保留仅兼容旧配置。</summary>
        public double InitialSocRandomRange { get; set; } = 0;
        public double PackInternalResistance { get; set; } // 模组总内阻(Ohm)
        public double CoolingEfficiency { get; set; } = 0.7; // 冷却系统效率(0-1)

        /// <summary>
        /// 选中的电芯模型；为空时沿用 <see cref="NominalVoltage"/>/<see cref="NominalCapacity"/>
        /// 与内置默认 OCV 曲线（兼容旧配置与旧单测）。
        /// </summary>
        public CellModelConfig? CellModel { get; set; }
    }

    // 模组状态
    public class PackState
    {
        public double TotalVoltage { get; set; }       // 模组总电压(V)
        /// <summary>平衡总电压 (V)：各串联段平衡开路电压之和，不含充电/放电倍率极化与内阻压降。</summary>
        public double TotalOpenCircuitVoltage { get; set; }
        public double TotalCurrent { get; set; }       // 模组总电流(A)
        public double MaxCellVoltage { get; set; }     // 最大单体电压(V)
        public double MinCellVoltage { get; set; }     // 最小单体电压(V)
        /// <summary>最大单体平衡开路电压 (V)：仅由 SOC 决定。</summary>
        public double MaxCellOpenCircuitVoltage { get; set; }
        /// <summary>最小单体平衡开路电压 (V)：仅由 SOC 决定。</summary>
        public double MinCellOpenCircuitVoltage { get; set; }
        public double AvgCellVoltage { get; set; }     // 平均单体电压(V)
        public double MaxCellTemp { get; set; }        // 最高单体温度(°C)
        public double MinCellTemp { get; set; }        // 最低单体温度(°C)
        public double AvgCellTemp { get; set; }        // 平均单体温度(°C)
        public double MaxSOC { get; set; }             // 最大单体SOC
        public double MinSOC { get; set; }             // 最小单体SOC
        public double AvgSOC { get; set; }             // 平均SOC
        public double StateOfHealth { get; set; }      // 模组健康度(0-1)
        public double RemainingCapacity { get; set; }   // 剩余容量(Ah)
        public double TotalCapacity { get; set; }      // 当前总容量(Ah)
        public DateTime Timestamp { get; set; }        // 状态时间
        public List<CellState> CellStates { get; set; } = new(); // 所有电芯状态
    }

    /// <summary>候选电流下的模组电压预测：总电压按各串联段并联电芯平均，最值为全部电芯的最值。</summary>
    public readonly record struct PackVoltagePrediction(
        double TotalVoltage,
        double MaxCellVoltage,
        double MinCellVoltage);

    public class BatteryPackSimulator
    {
        private readonly PackConfiguration _config;
        private readonly List<List<LiFePO4CellSimulator>> _cells; // 二维数组表示串并联结构
        private readonly Random _random = new Random();
        private PackState _currentState = new();

        // 电芯模型覆盖后的单芯容量（Ah）：优先使用配置值（工厂已按模型填充，保留簇/包级差异）。
        private double EffectiveCellCapacity =>
            _config.NominalCapacity > 0
                ? _config.NominalCapacity
                : _config.CellModel?.NominalCapacityAh ?? 0;

        // 构造函数
        public BatteryPackSimulator(PackConfiguration config)
        {
            _config = config;
            _cells = new List<List<LiFePO4CellSimulator>>();

            var model = config.CellModel;
            var ocvProfile = model != null ? new CellOcvProfile(model) : null;
            double baseCapacity = EffectiveCellCapacity > 0
                ? EffectiveCellCapacity
                : model?.NominalCapacityAh ?? 0;
            double baseVoltage = _config.NominalVoltage > 0
                ? _config.NominalVoltage
                : model?.NominalVoltage ?? 3.2;
            double minVoltage = model?.MinVoltage ?? 2.5;
            double maxVoltage = model?.MaxVoltage ?? 3.65;
            double baseResistance = model?.InternalResistanceOhm ?? 0.0002;
            double mass = model?.MassKg ?? 0.05;

            // 初始化所有电芯
            for (int s = 0; s < config.SeriesCount; s++)
            {
                var parallelCells = new List<LiFePO4CellSimulator>();
                for (int p = 0; p < config.ParallelCount; p++)
                {
                    // 创建电芯规格 - 添加随机差异模拟不一致性
                    var cellSpec = new CellSpecifications
                    {
                        NominalCapacity = baseCapacity * (1 + (_random.NextDouble() - 0.5) * 0.02), // ±2%容量差异
                        NominalVoltage = baseVoltage,
                        MinVoltage = minVoltage,
                        MaxVoltage = maxVoltage,
                        InitialSOC = Math.Clamp(config.InitialSoc, 0.0, 1.0),
                        InternalResistance = baseResistance * (1 + (_random.NextDouble() - 0.5) * 0.1), // ±10%内阻差异
                        Mass = mass,
                        Volume = 0.0001,
                        OcvProfile = ocvProfile,
                        SpecificHeatJPerKgK = model?.SpecificHeatJPerKgK ?? 900,
                        ThermalCoolingWPerK = model?.ThermalCoolingWPerK ?? 0.5,
                        HeatGenerationScale = model?.HeatGenerationScale ?? 1.0,
                        CoolingFactorRefCelsius = model?.CoolingFactorRefCelsius ?? 25,
                        CoolingFactorMinAtCelsius = model?.CoolingFactorMinAtCelsius ?? 55,
                        CoolingFactorMinFraction = model?.CoolingFactorMinFraction ?? 0.3
                    };

                    parallelCells.Add(new LiFePO4CellSimulator(cellSpec));
                }
                _cells.Add(parallelCells);
            }

            UpdatePackState(0, 25.0, DateTime.Now);
        }

        // 获取当前模组状态
        public PackState GetPackState() => _currentState;
        public PackConfiguration GetPackConfiguration() => _config;

        /// <summary>
        /// 按候选模组电流预测全部电芯端电压（只读）。充电为正、放电为负；
        /// 不扫描温度/老化变化，仅按当前 SOC、倍率偏移与内阻计算。
        /// </summary>
        public PackVoltagePrediction PredictVoltage(double packCurrent, double horizonSec = 0)
        {
            double parallel = Math.Max(1, _config.ParallelCount);
            double cellCurrent = packCurrent / parallel;
            double totalVoltage = 0;
            double maxCellVoltage = double.MinValue;
            double minCellVoltage = double.MaxValue;

            foreach (var series in _cells)
            {
                if (series.Count == 0)
                    continue;

                double seriesSum = 0;
                foreach (var cell in series)
                {
                    double v = cell.PredictVoltage(cellCurrent, horizonSec);
                    seriesSum += v;
                    if (v > maxCellVoltage) maxCellVoltage = v;
                    if (v < minCellVoltage) minCellVoltage = v;
                }
                totalVoltage += seriesSum / series.Count;
            }

            if (maxCellVoltage < minCellVoltage)
            {
                maxCellVoltage = 0;
                minCellVoltage = 0;
            }
            return new PackVoltagePrediction(totalVoltage, maxCellVoltage, minCellVoltage);
        }

        /// <summary>等效运算时只预测代表电芯（首串首并）的端电压。</summary>
        public double PredictRepresentativeCellVoltage(double packCurrent, double horizonSec = 0)
        {
            double parallel = Math.Max(1, _config.ParallelCount);
            return _cells[0][0].PredictVoltage(packCurrent / parallel, horizonSec);
        }

        /// <summary>读取指定串/并位置的电芯状态。返回的是当前对象，下一步更新后会被替换。</summary>
        public CellState GetCellState(int seriesIndex, int parallelIndex)
        {
            if (seriesIndex < 0 || seriesIndex >= _cells.Count)
                throw new ArgumentOutOfRangeException(nameof(seriesIndex));
            var row = _cells[seriesIndex];
            if (parallelIndex < 0 || parallelIndex >= row.Count)
                throw new ArgumentOutOfRangeException(nameof(parallelIndex));
            return row[parallelIndex].GetCurrentState();
        }

        /// <summary>把簇平均 SOC/温度写到代表电芯，作为等效运算的起点。</summary>
        public void SetRepresentative(double soc, double temperature)
        {
            var cell = _cells[0][0];
            cell.SetSoc(soc);
            cell.SetCellTemperature(temperature);
        }

        /// <summary>只推进代表电芯，不扫描其余电芯，也不做包内热扩散。</summary>
        public CellState StepRepresentativeCell(double cellCurrent, double nodeTempC, DateTime timeStamp, TimeSpan timeStep)
        {
            var cell = _cells[0][0];
            cell.Update(cellCurrent, nodeTempC, timeStamp, timeStep);
            return cell.GetCurrentState();
        }

        /// <summary>恢复逐芯运算前，把代表电芯的 SOC/温度铺到本包全部电芯。</summary>
        public void AlignAllCells(double soc, double temperature)
        {
            foreach (var series in _cells)
            {
                foreach (var cell in series)
                {
                    cell.SetSoc(soc);
                    cell.SetCellTemperature(temperature);
                }
            }
        }

        /// <summary>用单芯等效结果填写包汇总，不分配单体列表。</summary>
        public void ApplyEquivalentState(
            double cellVoltage,
            double cellOpenCircuitVoltage,
            double soc,
            double cellTemp,
            double soh,
            double cellRemainingAh,
            double packCurrent,
            DateTime timeStamp)
        {
            int series = Math.Max(1, _config.SeriesCount);
            int parallel = Math.Max(1, _config.ParallelCount);
            _currentState = new PackState
            {
                TotalVoltage = cellVoltage * series,
                TotalOpenCircuitVoltage = cellOpenCircuitVoltage * series,
                TotalCurrent = packCurrent,
                MaxCellVoltage = cellVoltage,
                MinCellVoltage = cellVoltage,
                AvgCellVoltage = cellVoltage,
                MaxCellOpenCircuitVoltage = cellOpenCircuitVoltage,
                MinCellOpenCircuitVoltage = cellOpenCircuitVoltage,
                MaxCellTemp = cellTemp,
                MinCellTemp = cellTemp,
                AvgCellTemp = cellTemp,
                MaxSOC = soc,
                MinSOC = soc,
                AvgSOC = soc,
                StateOfHealth = soh,
                RemainingCapacity = cellRemainingAh * parallel,
                TotalCapacity = EffectiveCellCapacity * parallel * soh,
                Timestamp = timeStamp,
                CellStates = new List<CellState>()
            };
        }

        /// <summary>热设模组内全部电芯 SOC，并刷新模组汇总。</summary>
        public void SetSoc(double soc)
        {
            foreach (var series in _cells)
            {
                foreach (var cell in series)
                    cell.SetSoc(soc);
            }

            UpdatePackState(_currentState?.TotalCurrent ?? 0, _currentState?.AvgCellTemp ?? 25.0, DateTime.UtcNow);
        }

        // 更新模组状态
        /// <param name="nodeTempC">电池节点温度（°C），作为电芯热环境。</param>
        public void Update(double packCurrent, double nodeTempC, DateTime timeStamp, TimeSpan timeStep)
        {
            // 计算每个电芯的电流 (考虑并联)
            double parallelCurrent = packCurrent / _config.ParallelCount;

            // 更新每个电芯
            // 1. 先更新所有电芯状态
            for (int s = 0; s < _config.SeriesCount; s++)
            {
                for (int p = 0; p < _config.ParallelCount; p++)
                {
                    _cells[s][p].Update(parallelCurrent, nodeTempC, timeStamp, timeStep);
                }
            }

            // 2. 热扩散：让每个cell温度向相邻电芯靠拢，模拟Pack内传热平滑温差
            // 只对串联方向做一维扩散
            int totalSeries = _config.SeriesCount;
            for (int p = 0; p < _config.ParallelCount; p++)
            {
                var temps = new double[totalSeries];
                for (int s = 0; s < totalSeries; s++)
                {
                    temps[s] = _cells[s][p].GetCurrentState().Temperature;
                }
                double diffusionCoeff = 0.2;
                var newTemps = new double[totalSeries];
                for (int s = 0; s < totalSeries; s++)
                {
                    double neighborSum = 0;
                    int neighborCount = 0;
                    if (s > 0)
                    {
                        neighborSum += temps[s - 1];
                        neighborCount++;
                    }
                    if (s < totalSeries - 1)
                    {
                        neighborSum += temps[s + 1];
                        neighborCount++;
                    }
                    double avgNeighbor = neighborCount > 0 ? neighborSum / neighborCount : temps[s];
                    newTemps[s] = temps[s] + diffusionCoeff * (avgNeighbor - temps[s]);
                }
                // 回写温度
                for (int s = 0; s < totalSeries; s++)
                {
                    _cells[s][p].SetCellTemperature(newTemps[s]);
                }
            }

            // 4. 更新模组状态
            UpdatePackState(packCurrent, nodeTempC, timeStamp);
        }

        // 计算并更新模组状态
        private void UpdatePackState(double packCurrent, double ambientTemp, DateTime timeStamp)
        {
            var cellStates = _cells.SelectMany(s => s.Select(p => p.GetCurrentState())).ToList();

            // 计算电压相关参数
            double totalVoltage = _cells.Sum(s => s.Average(p => p.GetCurrentState().Voltage));
            var cellVoltages = cellStates.Select(c => c.Voltage).ToList();
            double totalOpenCircuitVoltage = _cells.Sum(s => s.Average(p => p.GetCurrentState().OpenCircuitVoltage));
            var openCircuitVoltages = cellStates.Select(c => c.OpenCircuitVoltage).ToList();

            // 计算温度相关参数
            var cellTemps = cellStates.Select(c => c.Temperature).ToList();

            // 计算SOC相关参数
            var cellSOCs = cellStates.Select(c => c.SOC).ToList();

            // 计算容量相关参数
            // Pack 剩余容量 = 最弱串联段的并联之和（短板效应）
            double remainingCapacity = 0;
            for (int s = 0; s < _config.SeriesCount; s++)
            {
                double seriesSegmentCapacity = _cells[s].Sum(c => c.GetCurrentState().RemainingCapacity);
                if (s == 0 || seriesSegmentCapacity < remainingCapacity)
                    remainingCapacity = seriesSegmentCapacity;
            }
            double totalCapacity = EffectiveCellCapacity * _config.ParallelCount * cellStates.Average(c => 1 - c.Age);

            // 更新模组状态
            _currentState = new PackState
            {
                TotalVoltage = totalVoltage,
                TotalOpenCircuitVoltage = totalOpenCircuitVoltage,
                TotalCurrent = packCurrent,
                MaxCellVoltage = cellVoltages.Max(),
                MinCellVoltage = cellVoltages.Min(),
                AvgCellVoltage = cellVoltages.Average(),
                MaxCellOpenCircuitVoltage = openCircuitVoltages.Max(),
                MinCellOpenCircuitVoltage = openCircuitVoltages.Min(),
                MaxCellTemp = cellTemps.Max(),
                MinCellTemp = cellTemps.Min(),
                AvgCellTemp = cellTemps.Average(),
                MaxSOC = cellSOCs.Max(),
                MinSOC = cellSOCs.Min(),
                AvgSOC = cellSOCs.Average(),
                StateOfHealth = cellStates.Average(c => 1 - c.Age),
                RemainingCapacity = remainingCapacity,
                TotalCapacity = totalCapacity,
                Timestamp = timeStamp,
                CellStates = cellStates
            };
        }

        // 获取模组SOC (基于最小单体SOC)
        public double GetPackSOC()
        {
            return _currentState.MinSOC; // 保守估计，使用最低单体SOC
        }

        // 获取模组SOH (平均健康度)
        public double GetPackSOH()
        {
            return _currentState.StateOfHealth;
        }

        // 平衡控制模拟
        // public void ApplyBalancing(int seriesIndex, double balancingCurrent, TimeSpan duration)
        // {
        //     if (seriesIndex < 0 || seriesIndex >= _config.SeriesCount)
        //         throw new ArgumentOutOfRangeException(nameof(seriesIndex));

        //     double deltaSOC = balancingCurrent * duration.TotalHours / _config.NominalCapacity;

        //     // 对指定串联组的所有并联电芯进行放电平衡
        //     foreach (var cell in _cells[seriesIndex])
        //     {
        //         var state = cell.GetCurrentState();
        //         cell.Update(-balancingCurrent, state.Temperature, duration);
        //     }

        //     UpdatePackState(_currentState.TotalCurrent, _currentState.AvgCellTemp, duration);
        // }

        // 示例使用
        //public static void Main(string[] args)
        //{
        //    // 创建模组配置 (例如: 12串4并的模组)
        //    var packConfig = new PackConfiguration
        //    {
        //        SeriesCount = 12,
        //        ParallelCount = 4,
        //        NominalVoltage = 3.2,
        //        NominalCapacity = 3.2, // 3.2Ah
        //        PackInternalResistance = 0.05 // 50mOhm
        //    };

        //    // 创建电池模组
        //    var pack = new BatteryPackSimulator(packConfig);

        //    // 模拟充放电循环
        //    Console.WriteLine("时间\t总电压\t电流\tMinSOC\tMaxSOC\tMinV\tMaxV\tMinT\tMaxT\tSOH");

        //    // 1C恒流充电1小时
        //    double chargeCurrent = packConfig.NominalCapacity * packConfig.ParallelCount; // 1C充电电流
        //    for (int i = 0; i < 60; i++)
        //    {
        //        pack.Update(chargeCurrent, 25.0, TimeSpan.FromMinutes(1));
        //        PrintPackState(pack, i + 1);
        //    }

        //    // 静置30分钟
        //    for (int i = 0; i < 30; i++)
        //    {
        //        pack.Update(0.0, 25.0, TimeSpan.FromMinutes(1));
        //        PrintPackState(pack, 60 + i + 1);
        //    }

        //    // 1C恒流放电1小时
        //    double dischargeCurrent = -packConfig.NominalCapacity * packConfig.ParallelCount; // 1C放电电流
        //    for (int i = 0; i < 60; i++)
        //    {
        //        pack.Update(dischargeCurrent, 25.0, TimeSpan.FromMinutes(1));
        //        PrintPackState(pack, 90 + i + 1);
        //    }

        //    // 模拟平衡操作 (对电压最高的串联组进行平衡)
        //    var state = pack.GetPackState();
        //    int maxVoltageIndex = Array.IndexOf(state.CellStates.Select(c => c.Voltage).ToArray(), state.MaxCellVoltage);
        //    Console.WriteLine($"\n执行平衡操作: 对串联组{maxVoltageIndex}进行放电平衡");
        //    pack.ApplyBalancing(maxVoltageIndex, 0.5, TimeSpan.FromMinutes(10)); // 0.5A平衡电流，持续10分钟
        //    PrintPackState(pack, 151);
        //}

        private void PrintPackState(BatteryPackSimulator pack, int minute)
        {
            var state = pack.GetPackState();
            Console.WriteLine($"{minute}min\t{state.TotalVoltage:F2}V\t{state.TotalCurrent:F1}A\t" +
                              $"{state.MinSOC * 100:F1}%\t{state.MaxSOC * 100:F1}%\t" +
                              $"{state.MinCellVoltage:F2}V\t{state.MaxCellVoltage:F2}V\t" +
                              $"{state.MinCellTemp:F1}°C\t{state.MaxCellTemp:F1}°C\t" +
                              $"{state.StateOfHealth * 100:F1}%");
        }
    }
}
