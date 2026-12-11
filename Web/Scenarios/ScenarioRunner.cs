using System;
using EssSimulator.EssDeviceSimModel;
using log4net;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>场景运行状态快照（GET /api/scenarios/status）。</summary>
    public sealed class ScenarioRunStatus
    {
        /// <summary>场景已加载且尚未播完（仿真主循环每个物理步推进一次）。</summary>
        public bool Running { get; set; }

        /// <summary>已播完并停在末值。</summary>
        public bool Completed { get; set; }

        public string? ScenarioId { get; set; }
        public string? ScenarioName { get; set; }
        public double Speed { get; set; }
        public double ScenarioTimeSeconds { get; set; }
        public double DurationSeconds { get; set; }
        public DateTime? StartedAtUtc { get; set; }

        /// <summary>最近一次下发的值；null 表示该量不由场景驱动。</summary>
        public double? LoadActiveKw { get; set; }
        public double? LoadReactiveKvar { get; set; }
        public double? IrradianceWm2 { get; set; }
        public double? TemperatureC { get; set; }
    }

    /// <summary>
    /// 场景复现运行器：按墙钟 × 倍速推进场景时间，每个物理步把曲线值下发给负载、光伏与热网络。
    /// 挂在 <see cref="AfterPlantStep"/> 末尾（<see cref="PlantEngine.Step"/> 之后），下一步生效。
    /// 播完停在末值；手动停止同样保持当前值，不回滚。
    /// </summary>
    public sealed class ScenarioRunner : IAfterPlantStep
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(ScenarioRunner));

        /// <summary>
        /// 负载设定值的下发死区。曲线爬坡时每个物理步（100 ms）都会变，低于死区的变化不下发，
        /// 避免 <c>SimStateChangeLogger</c> 每步刷一行；播完时的末值总是精确下发。
        /// </summary>
        public const double LoadApplyDeadband = 0.5;

        private readonly object _gate = new();
        private readonly Func<DateTime> _utcNow;

        private ScenarioDefinition? _scenario;
        private double _speed = 1;
        private DateTime _startedAtUtc;
        private double _scenarioTimeSeconds;
        private double _durationSeconds;
        private bool _completed;
        private double? _lastLoadActiveKw;
        private double? _lastLoadReactiveKvar;
        private double? _currentIrradianceWm2;
        private double? _currentTemperatureC;

        public ScenarioRunner(Func<DateTime>? utcNow = null) =>
            _utcNow = utcNow ?? (() => DateTime.UtcNow);

        /// <summary>加载并开始运行场景；已有场景在跑时直接切换。</summary>
        public ScenarioRunStatus Start(ScenarioDefinition scenario, double? speedOverride = null)
        {
            if (scenario == null)
                throw new ArgumentNullException(nameof(scenario));

            var errors = ScenarioValidator.NormalizeAndValidate(scenario);
            if (errors.Count > 0)
                throw new ArgumentException(string.Join("；", errors));

            double speed = speedOverride ?? scenario.Speed;
            if (!ScenarioValidator.IsValidSpeed(speed))
                throw new ArgumentException($"倍速须在 {ScenarioValidator.MinSpeed}~{ScenarioValidator.MaxSpeed} 之间");

            double duration;
            lock (_gate)
            {
                _scenario = Clone(scenario);
                _speed = speed;
                _startedAtUtc = _utcNow();
                _scenarioTimeSeconds = 0;
                _durationSeconds = ScenarioCurveEvaluator.DurationSeconds(scenario);
                _completed = false;
                _lastLoadActiveKw = null;
                _lastLoadReactiveKvar = null;
                _currentIrradianceWm2 = null;
                _currentTemperatureC = null;
                duration = _durationSeconds;
            }

            Log.Info($"[场景复现] 开始运行「{scenario.Name}」：倍速 {speed}x，时长 {duration:0.##} s（场景时间）");
            return GetStatus();
        }

        /// <summary>停止推进；负载/光照/温度保持当前值。</summary>
        public ScenarioRunStatus Stop()
        {
            string? name;
            lock (_gate)
            {
                name = _scenario?.Name;
                _scenario = null;
                _completed = false;
            }

            if (name != null)
                Log.Info($"[场景复现] 已停止「{name}」，各量保持当前值");

            return GetStatus();
        }

        public ScenarioRunStatus GetStatus()
        {
            lock (_gate)
            {
                return new ScenarioRunStatus
                {
                    Running = _scenario != null && !_completed,
                    Completed = _scenario != null && _completed,
                    ScenarioId = _scenario?.Id,
                    ScenarioName = _scenario?.Name,
                    Speed = _speed,
                    ScenarioTimeSeconds = _scenarioTimeSeconds,
                    DurationSeconds = _durationSeconds,
                    StartedAtUtc = _scenario != null ? _startedAtUtc : null,
                    LoadActiveKw = _lastLoadActiveKw,
                    LoadReactiveKvar = _lastLoadReactiveKvar,
                    IrradianceWm2 = _currentIrradianceWm2,
                    TemperatureC = _currentTemperatureC
                };
            }
        }

        public void AfterPlantStep(EnergyStorageSystem ess, DateTime simTime, TimeSpan elapsed) => Tick(ess);

        /// <summary>
        /// 推进一次：按当前墙钟求场景时间并下发。测试可直接调用。
        /// 全程持锁：Start/Stop 不会与一次下发交错，模型里不会混入上一场景的值。
        /// </summary>
        public void Tick(EnergyStorageSystem ess)
        {
            if (ess == null)
                return;

            lock (_gate)
            {
                var scenario = _scenario;
                if (scenario == null || _completed)
                    return;

                double wallSeconds = Math.Max(0, (_utcNow() - _startedAtUtc).TotalSeconds);
                double time = wallSeconds * _speed;
                bool finished = time >= _durationSeconds;
                if (finished)
                    time = _durationSeconds;

                Apply(ess, scenario, time, force: finished);
                _scenarioTimeSeconds = time;

                if (finished)
                {
                    _completed = true;
                    Log.Info($"[场景复现]「{scenario.Name}」已播完，停在末值");
                }
            }
        }

        private void Apply(EnergyStorageSystem ess, ScenarioDefinition scenario, double time, bool force)
        {
            double? active = ScenarioCurveEvaluator.Evaluate(scenario.LoadActiveKw.Points, time);
            double? reactive = ScenarioCurveEvaluator.Evaluate(scenario.LoadReactiveKvar.Points, time);
            double? irradiance = ScenarioCurveEvaluator.Evaluate(scenario.IrradianceWm2.Points, time);
            double? temperature = ScenarioCurveEvaluator.Evaluate(scenario.TemperatureC.Points, time);

            if (active.HasValue && (force || NeedsApply(_lastLoadActiveKw, active.Value)))
            {
                ess.SetLoadCharacteristic("activePower", active.Value);
                _lastLoadActiveKw = active.Value;
            }

            if (reactive.HasValue && (force || NeedsApply(_lastLoadReactiveKvar, reactive.Value)))
            {
                ess.SetLoadCharacteristic("reactivePower", reactive.Value);
                _lastLoadReactiveKvar = reactive.Value;
            }

            if (irradiance.HasValue || temperature.HasValue)
                ess.ApplyPvClimate(irradiance, temperature);

            if (temperature.HasValue)
                ess.Thermal.OutdoorOverrideCelsius = temperature.Value;

            _currentIrradianceWm2 = irradiance;
            _currentTemperatureC = temperature;
        }

        private static bool NeedsApply(double? last, double next) =>
            !last.HasValue || Math.Abs(last.Value - next) >= LoadApplyDeadband;

        /// <summary>运行器持有自己的副本：之后保存/删除场景文件不影响正在跑的这一遍。</summary>
        private static ScenarioDefinition Clone(ScenarioDefinition source) => new()
        {
            SchemaVersion = source.SchemaVersion,
            Id = source.Id,
            Name = source.Name,
            Description = source.Description,
            Speed = source.Speed,
            LoadActiveKw = CloneCurve(source.LoadActiveKw),
            LoadReactiveKvar = CloneCurve(source.LoadReactiveKvar),
            IrradianceWm2 = CloneCurve(source.IrradianceWm2),
            TemperatureC = CloneCurve(source.TemperatureC),
            CreatedAtUtc = source.CreatedAtUtc,
            UpdatedAtUtc = source.UpdatedAtUtc
        };

        private static ScenarioCurve CloneCurve(ScenarioCurve? source)
        {
            var clone = new ScenarioCurve();
            if (source?.Points == null)
                return clone;

            foreach (var p in source.Points)
                clone.Points.Add(new ScenarioCurvePoint { TimeSeconds = p.TimeSeconds, Value = p.Value });
            return clone;
        }
    }
}
