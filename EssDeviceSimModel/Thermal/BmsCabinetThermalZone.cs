using System;
using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel.Thermal
{
    /// <summary>
    /// 单个 BMS 柜体：室外(边界) — 外壳 — 柜内空气 — 电池等效热容。
    /// 电池损耗注入电池节点；空调闭环从空气节点抽热。
    /// <para>
    /// 长步长防护：显式欧拉 + 空调功率控制对步长敏感，墙钟跳变（进程挂起、系统睡眠、系统时钟校正）
    /// 会让一次 <see cref="Step"/> 的 dt 从 0.1 s 变成数十分钟甚至数小时。此时若照常按
    /// P·dt 抽热，空气节点会被一脚踩到 -200 ℃ 量级。因此内部把长步长拆成
    /// ≤ <see cref="MaxSubStepSeconds"/> 的子步，并对本子步抽热量做「不越过设定点」限幅，
    /// 最后对节点温度做物理限幅兜底。
    /// </para>
    /// </summary>
    public sealed class BmsCabinetThermalZone
    {
        public const string OutdoorId = "outdoor";
        public const string ShellId = "shell";
        public const string AirId = "air";
        public const string BatteryId = "battery";

        /// <summary>单次热步允许的最大子步长（s）。远小于最小热时间常数（C_air/G ≈ 300 s），保证显式欧拉稳定。</summary>
        public const double MaxSubStepSeconds = 5.0;

        /// <summary>单次 <see cref="Step"/> 最多推进的时长（s）：兜底防止异常 dt（如时钟跳变到几十年）拆分出天量子步。</summary>
        public const double MaxTotalStepSeconds = 24 * 3600.0;

        private readonly BmsCabinetThermalConfig _cfg;
        private readonly ThermalNetwork _network;
        private bool _hvacCoolingActive;

        public BmsCabinetThermalZone(string zoneId, BmsCabinetThermalConfig cfg, double initialTempCelsius)
        {
            ZoneId = zoneId ?? throw new ArgumentNullException(nameof(zoneId));
            _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
            _network = new ThermalNetwork();

            _network.AddNode(new ThermalNode(OutdoorId, 1, initialTempCelsius, isBoundary: true));
            _network.AddNode(new ThermalNode(ShellId, _cfg.ShellThermalCapacityJPerK, initialTempCelsius));
            _network.AddNode(new ThermalNode(AirId, _cfg.AirThermalCapacityJPerK, initialTempCelsius));
            _network.AddNode(new ThermalNode(BatteryId, _cfg.BatteryThermalCapacityJPerK, initialTempCelsius));

            _network.AddEdge(new ThermalEdge(OutdoorId, ShellId, _cfg.OutdoorToShellResistanceKPerW));
            _network.AddEdge(new ThermalEdge(ShellId, AirId, _cfg.ShellToAirResistanceKPerW));
            _network.AddEdge(new ThermalEdge(BatteryId, AirId, _cfg.BatteryToAirResistanceKPerW));

            AirConditioningOn = _cfg.HvacEnabled;
            CoolingSetpointCelsius = _cfg.HvacSetpointCelsius;
        }

        public string ZoneId { get; }

        /// <summary>空调开机状态（外部可控，默认取配置 HvacEnabled）。true 时按回差控制制冷，把柜内空气稳定在设定温度附近。</summary>
        public bool AirConditioningOn { get; set; }

        /// <summary>本柜制冷设定温度（°C），默认取配置 HvacSetpointCelsius；可经 BMS 空调控制点调整。</summary>
        public double CoolingSetpointCelsius { get; set; }

        public double CabinetAirCelsius => _network.GetNode(AirId).TemperatureCelsius;
        public double ShellCelsius => _network.GetNode(ShellId).TemperatureCelsius;
        public double BatteryNodeCelsius => _network.GetNode(BatteryId).TemperatureCelsius;
        public double OutdoorCelsius => _network.GetNode(OutdoorId).TemperatureCelsius;

        /// <summary>上一步电池欧姆损耗（W），本步注入电池节点。</summary>
        public double PendingBatteryHeatW { get; set; }

        /// <summary>本步实际空调抽热功率（W，正值表示制冷）。</summary>
        public double LastHvacCoolingWatts { get; private set; }

        /// <summary>空调压缩机是否处于制冷状态。</summary>
        public bool IsHvacCooling => _hvacCoolingActive && LastHvacCoolingWatts > 1e-3;

        public void Step(TimeSpan dt, double outdoorCelsius)
        {
            _network.GetNode(OutdoorId).TemperatureCelsius = outdoorCelsius;
            _network.GetNode(BatteryId).HeatInjectionW += PendingBatteryHeatW;
            PendingBatteryHeatW = 0;

            // 长步长拆子步：正常 0.1 s 周期时只有 1 个子步，无额外开销。
            double totalSeconds = Math.Clamp(dt.TotalSeconds, 0, MaxTotalStepSeconds);
            int subSteps = Math.Max(1, (int)Math.Ceiling(totalSeconds / MaxSubStepSeconds));
            double subSeconds = totalSeconds / subSteps;

            for (int i = 0; i < subSteps; i++)
            {
                LastHvacCoolingWatts = ApplyHvacCooling(subSeconds);
                _network.Step(TimeSpan.FromSeconds(subSeconds));
                ClampTemperatures();
            }
        }

        private double ApplyHvacCooling(double dtSeconds)
        {
            if (!AirConditioningOn || _cfg.HvacCoolingPowerW <= 0)
            {
                _hvacCoolingActive = false;
                return 0;
            }

            double airT = _network.GetNode(AirId).TemperatureCelsius;
            double set = CoolingSetpointCelsius;
            double hyst = Math.Max(0, _cfg.HvacHysteresisCelsius);

            // 回差：过热开启，冷却到设定关闭
            if (!_hvacCoolingActive && airT >= set + hyst)
                _hvacCoolingActive = true;
            else if (_hvacCoolingActive && airT <= set)
                _hvacCoolingActive = false;

            if (!_hvacCoolingActive)
                return 0;

            double error = airT - set;
            if (error <= 0)
            {
                _hvacCoolingActive = false;
                return 0;
            }

            double gain = Math.Max(0, _cfg.HvacProportionalGainWPerK);
            double cool = Math.Min(_cfg.HvacCoolingPowerW, error * gain);

            // 本子步最多把空气从 airT 拉到设定点：避免长步长/大增益时一脚踩穿设定点（反算等效功率）。
            double capacityJPerK = Math.Max(1e-9, _cfg.AirThermalCapacityJPerK);
            double maxCoolW = error * capacityJPerK / Math.Max(dtSeconds, 1e-6);
            cool = Math.Min(cool, maxCoolW);

            _network.GetNode(AirId).HeatInjectionW -= cool;
            return cool;
        }

        /// <summary>数值兜底：把热网络节点限制在物理量程内，避免异常步长/参数把柜温拉到 -200 ℃ 或 +1000 ℃。</summary>
        private void ClampTemperatures()
        {
            double min = _cfg.MinTemperatureCelsius;
            double max = _cfg.MaxTemperatureCelsius;
            if (max < min)
                (min, max) = (max, min);

            ClampNode(ShellId, min, max);
            ClampNode(AirId, min, max);
            ClampNode(BatteryId, min, max);
        }

        private void ClampNode(string nodeId, double min, double max)
        {
            var node = _network.GetNode(nodeId);
            if (!double.IsFinite(node.TemperatureCelsius))
            {
                // 非有限值（参数异常/除零）：回到室外温度兜底，避免 NaN 扩散到点表和界面
                double outdoor = _network.GetNode(OutdoorId).TemperatureCelsius;
                node.TemperatureCelsius = double.IsFinite(outdoor) ? outdoor : min;
                return;
            }

            node.TemperatureCelsius = Math.Clamp(node.TemperatureCelsius, min, max);
        }
    }
}
