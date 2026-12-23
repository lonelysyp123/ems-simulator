using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Capabilities;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    /// <summary>
    /// 单台 35 kV 柴发：并网 PQ 注入 + 启停/同期/减载时序；可选失电转孤岛 V/f 带载。
    /// 未启用 Island 模式时保持旧保护行为：主断分闸或母线失压只分出口断路器并冷却。
    /// 所有可变状态由 <see cref="_gate"/> 保护，供仿真线程和 Web 控制线程共用。
    /// </summary>
    public sealed partial class DieselGeneratorDevice : IDeviceCapabilityProvider
    {
        private const double Epsilon = 1e-9;
        private const DieselGeneratorAlarm NonTripAlarms =
            DieselGeneratorAlarm.SyncTimeout
            | DieselGeneratorAlarm.Overload
            | DieselGeneratorAlarm.ReversePower
            | DieselGeneratorAlarm.FuelLow;
        private readonly object _gate = new();
        private readonly DieselGeneratorConfig _config;
        private readonly double _ratedApparentPowerKva;
        private readonly double _maxActivePowerKw;
        private readonly double _minActivePowerKw;

        private DieselGeneratorRunState _runState = DieselGeneratorRunState.Stopped;
        private double _stateElapsedSec;
        private bool _engineRunning;
        private bool _breakerClosed;
        private double _busLineVoltageV;
        private double _frequencyHz;
        private bool _gridAvailable;
        private double _gridPhaseAngleDeg;
        private double _rotorPhaseAngleDeg;
        private double _generatorFrequencyHz;

        private double _requestedActiveKw;
        private double _requestedReactiveKvar;
        private double _activeTargetKw;
        private double _reactiveTargetKvar;
        private double _activeOutputKw;
        private double _reactiveOutputKvar;

        private bool _closeRequested;
        private double _syncQualifiedSec;
        private double _closeWaitSec;
        private double _unloadStartActiveKw;
        private double _unloadStartReactiveKvar;
        private DieselGeneratorAlarm _alarms;
        private double _activeEnergyKwh;
        private double _runningHours;

        public DieselGeneratorDevice(string deviceId, DieselGeneratorConfig config)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("DeviceId 不能为空", nameof(deviceId));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            ValidateConfig(_config);

            DeviceId = deviceId;
            _ratedApparentPowerKva = _config.RatedPowerKw / _config.RatedPowerFactor;
            _maxActivePowerKw = Math.Min(
                _config.MaxActivePowerKw > 0 ? _config.MaxActivePowerKw : _config.RatedPowerKw,
                _ratedApparentPowerKva);
            _minActivePowerKw = Math.Clamp(_config.MinActivePowerKw, 0, _maxActivePowerKw);
            _busLineVoltageV = _config.AcNominalLineVoltageV;
            _frequencyHz = _config.FrequencyNominalHz;
            UpdateEffectiveTargets();
        }

        public string DeviceId { get; }
        public string Name => _config.Name;
        public string BusId => RuntimeBusIds.Station35;
        public double RatedApparentPowerKva => _ratedApparentPowerKva;
        public double ActivePowerLimitKw => _maxActivePowerKw;
        public double ActivePowerOutputKw
        {
            get { lock (_gate) return _activeOutputKw; }
        }
        public double ReactivePowerOutputKvar
        {
            get { lock (_gate) return _reactiveOutputKvar; }
        }

        /// <summary>当前周期由站内母线采样得到的电压/频率与主断状态。</summary>
        public void SetGridState(
            double busLineVoltageV,
            double frequencyHz,
            bool mainBreakerClosed,
            double? utilityVoltagePu = null,
            double? utilityFrequencyHz = null)
        {
            lock (_gate)
            {
                _busLineVoltageV = double.IsFinite(busLineVoltageV) ? Math.Max(0, busLineVoltageV) : 0;
                _frequencyHz = double.IsFinite(frequencyHz) ? Math.Max(0, frequencyHz) : 0;
                _mainBreakerClosed = mainBreakerClosed;
                _gridAvailable = mainBreakerClosed
                    && _busLineVoltageV > 1.0
                    && _frequencyHz > 1.0;

                if (utilityVoltagePu.HasValue || utilityFrequencyHz.HasValue)
                {
                    _utilityVoltagePu = utilityVoltagePu is double pu && double.IsFinite(pu) ? Math.Max(0, pu) : 0;
                    _utilityFrequencyHz = utilityFrequencyHz is double f && double.IsFinite(f) ? Math.Max(0, f) : 0;
                }
                else if (mainBreakerClosed)
                {
                    _utilityVoltagePu = _busLineVoltageV / Math.Max(1, _config.AcNominalLineVoltageV);
                    _utilityFrequencyHz = _frequencyHz;
                }
                else
                {
                    _utilityVoltagePu = 0;
                    _utilityFrequencyHz = 0;
                }
                _utilityAvailable = _utilityVoltagePu > 0.02 && _utilityFrequencyHz > 1.0;
            }
        }

        public bool TryStart(out string message)
        {
            lock (_gate)
            {
                switch (_runState)
                {
                    case DieselGeneratorRunState.Starting:
                    case DieselGeneratorRunState.Ready:
                    case DieselGeneratorRunState.Connected:
                        message = "柴发已在运行或启动流程中";
                        return true;
                    case DieselGeneratorRunState.Unloading:
                        message = "柴发停机流程尚未结束，不能启动";
                        return false;
                    case DieselGeneratorRunState.Cooling:
                        message = "柴发正在冷却，冷却结束进入 Stopped 后才能启动";
                        return false;
                    case DieselGeneratorRunState.Fault:
                        message = "柴发故障锁存，请先复位";
                        return false;
                }

                _runState = DieselGeneratorRunState.Starting;
                _stateElapsedSec = 0;
                _engineRunning = false;
                _breakerClosed = false;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _generatorFrequencyHz = 0;
                _closeRequested = false;
                _syncQualifiedSec = 0;
                _closeWaitSec = 0;
                ResetIslandRuntime(false);
                _rotorPhaseAngleDeg = NormalizeAngle(
                    _gridPhaseAngleDeg + _config.InitialPhaseAngleDeg);
                _alarms = DieselGeneratorAlarm.None;
                UpdateEffectiveTargets();
                message = "柴发启动命令已受理";
                return true;
            }
        }

        public bool TryStop(out string message)
        {
            lock (_gate)
            {
                switch (_runState)
                {
                    case DieselGeneratorRunState.Stopped:
                        message = "柴发已停机";
                        return true;
                    case DieselGeneratorRunState.Fault:
                        message = "柴发故障锁存，请先复位";
                        return false;
                    case DieselGeneratorRunState.Starting:
                        _runState = DieselGeneratorRunState.Stopped;
                        _stateElapsedSec = 0;
                        _engineRunning = false;
                        _breakerClosed = false;
                        _activeOutputKw = 0;
                        _reactiveOutputKvar = 0;
                        _closeRequested = false;
                        _syncQualifiedSec = 0;
                        ResetIslandRuntime(false);
                        message = "启动过程中已停止柴油机";
                        return true;
                    case DieselGeneratorRunState.IslandForming:
                        _runState = DieselGeneratorRunState.Stopped;
                        _stateElapsedSec = 0;
                        _engineRunning = false;
                        _breakerClosed = false;
                        _activeOutputKw = 0;
                        _reactiveOutputKvar = 0;
                        _generatorFrequencyHz = 0;
                        ResetIslandRuntime(true);
                        message = "孤岛建压过程中已停止柴油机";
                        return true;
                    case DieselGeneratorRunState.Islanded:
                        _unloadStartActiveKw = Math.Max(0, _activeOutputKw);
                        _unloadStartReactiveKvar = _reactiveOutputKvar;
                        OpenBreakerToCooling();
                        ResetIslandRuntime(true);
                        message = "已退出孤岛带载，柴发进入冷却停机";
                        return true;
                    case DieselGeneratorRunState.Ready:
                        _closeRequested = false;
                        _syncQualifiedSec = 0;
                        EnterCooling();
                        message = "柴发进入冷却停机";
                        return true;
                    case DieselGeneratorRunState.Connected:
                        _closeRequested = false;
                        _syncQualifiedSec = 0;
                        _unloadStartActiveKw = Math.Max(0, _activeOutputKw);
                        _unloadStartReactiveKvar = _reactiveOutputKvar;
                        _runState = DieselGeneratorRunState.Unloading;
                        _stateElapsedSec = 0;
                        message = "柴发开始减载停机";
                        return true;
                    case DieselGeneratorRunState.Unloading:
                    case DieselGeneratorRunState.Cooling:
                        message = "柴发停机流程已在进行";
                        return true;
                }

                message = "柴发已停机";
                return true;
            }
        }

        public bool TryRequestBreakerClose(out string message)
        {
            lock (_gate)
            {
                if (_runState == DieselGeneratorRunState.Connected && _breakerClosed)
                {
                    message = "柴发出口断路器已合闸";
                    return true;
                }
                if (_runState != DieselGeneratorRunState.Ready)
                {
                    message = _runState == DieselGeneratorRunState.Fault
                        ? "柴发故障锁存，不能合闸"
                        : "柴发未进入 Ready，不能合出口断路器";
                    return false;
                }
                if (!_gridAvailable)
                {
                    message = "主断未合或 35 kV 母线失压，禁止柴发同期合闸；失电隔离后须由孤岛模式建压";
                    return false;
                }

                _closeRequested = true;
                _syncQualifiedSec = 0;
                _closeWaitSec = 0;
                _alarms &= ~DieselGeneratorAlarm.SyncTimeout;
                message = "柴发合闸请求已受理，等待同期条件满足";
                return true;
            }
        }

        public bool TryOpenBreaker(out string message)
        {
            lock (_gate)
            {
                _closeRequested = false;
                _syncQualifiedSec = 0;
                if (!_breakerClosed)
                {
                    message = "柴发出口断路器已分闸";
                    return true;
                }

                OpenBreakerToCooling();
                ResetIslandRuntime(true);
                message = "柴发出口断路器已分闸，进入冷却";
                return true;
            }
        }

        public bool TryResetFault(out string message)
        {
            lock (_gate)
            {
                if (_runState == DieselGeneratorRunState.Fault)
                {
                    _runState = DieselGeneratorRunState.Stopped;
                    _stateElapsedSec = 0;
                    _engineRunning = false;
                    _breakerClosed = false;
                    _activeOutputKw = 0;
                    _reactiveOutputKvar = 0;
                    _closeRequested = false;
                    _syncQualifiedSec = 0;
                    _alarms = DieselGeneratorAlarm.None;
                    _generatorFrequencyHz = 0;
                    UpdateEffectiveTargets();
                    ResetIslandRuntime(false);
                    message = "柴发故障已复位";
                    return true;
                }

                _alarms = DieselGeneratorAlarm.None;
                UpdateEffectiveTargets();
                message = "柴发告警已复归";
                return true;
            }
        }

        /// <summary>紧急停机：立即分出口断路器、停机并锁存 EmergencyStop，需复位。</summary>
        public bool TryEmergencyStop(out string message)
        {
            lock (_gate)
            {
                ApplyTrip(DieselGeneratorAlarm.EmergencyStop);
                message = "柴发紧急停机，出口断路器已分闸";
                return true;
            }
        }

        /// <summary>
        /// 注入单个设备故障/告警位，供保护与 EMS 联调。
        /// FuelLow/Overload/ReversePower/SyncTimeout 仅置告警；其余故障立即跳闸锁存。
        /// </summary>
        public bool TryInjectFault(DieselGeneratorAlarm fault, out string message)
        {
            int raw = (int)fault;
            if (raw <= 0 || (raw & (raw - 1)) != 0 || !Enum.IsDefined(typeof(DieselGeneratorAlarm), fault))
            {
                message = "故障类型须为单个已定义的柴发告警位";
                return false;
            }

            lock (_gate)
            {
                if ((fault & ~NonTripAlarms) != 0)
                {
                    ApplyTrip(fault);
                    message = $"已注入故障 {fault}，柴发跳闸锁存";
                }
                else
                {
                    _alarms |= fault;
                    message = $"已注入告警 {fault}";
                }
                return true;
            }
        }

        public bool TrySetPower(double activePowerKw, double reactivePowerKvar, out string message)
        {
            if (!double.IsFinite(activePowerKw) || !double.IsFinite(reactivePowerKvar))
            {
                message = "柴发有功/无功设定必须为有限数值";
                return false;
            }

            lock (_gate)
            {
                _requestedActiveKw = activePowerKw;
                _requestedReactiveKvar = reactivePowerKvar;
                UpdateEffectiveTargets();
                bool limited = _alarms.HasFlag(DieselGeneratorAlarm.Overload)
                    || Math.Abs(_requestedActiveKw - _activeTargetKw) > 1e-6
                    || Math.Abs(_requestedReactiveKvar - _reactiveTargetKvar) > 1e-6;
                message = limited
                    ? $"柴发设定已限幅：P={_activeTargetKw:0.##} kW，Q={_reactiveTargetKvar:0.##} kvar"
                    : $"柴发设定：P={_activeTargetKw:0.##} kW，Q={_reactiveTargetKvar:0.##} kvar";
                return true;
            }
        }

        /// <summary>推进一个仿真步；dt 由 Host 固定步长传入。</summary>
        public void Step(TimeSpan step)
        {
            double dt = Math.Max(0, step.TotalSeconds);
            lock (_gate)
            {
                if (dt > 0)
                    AdvanceAngles(dt);
                switch (_runState)
                {
                    case DieselGeneratorRunState.Starting:
                        StepStarting(dt);
                        break;
                    case DieselGeneratorRunState.Ready:
                        StepReady(dt);
                        break;
                    case DieselGeneratorRunState.Connected:
                        StepConnected(dt);
                        break;
                    case DieselGeneratorRunState.Unloading:
                        StepUnloading(dt);
                        break;
                    case DieselGeneratorRunState.Cooling:
                        StepCooling(dt);
                        break;
                    case DieselGeneratorRunState.IslandForming:
                        StepIslandForming(dt);
                        break;
                    case DieselGeneratorRunState.Islanded:
                        StepIslanded(dt);
                        break;
                    default:
                        _activeOutputKw = 0;
                        _reactiveOutputKvar = 0;
                        break;
                }
                if (_engineRunning && dt > 0)
                    _runningHours += dt / 3600.0;
            }
        }

        public DieselGeneratorSnapshot GetSnapshot()
        {
            lock (_gate)
            {
                double apparent = Math.Sqrt(
                    _activeOutputKw * _activeOutputKw + _reactiveOutputKvar * _reactiveOutputKvar);
                double powerFactor = apparent > Epsilon && _activeOutputKw >= 0
                    ? _activeOutputKw / apparent
                    : 0;
                bool startCompleted = _engineRunning
                    && _runState is DieselGeneratorRunState.Ready
                        or DieselGeneratorRunState.Connected
                        or DieselGeneratorRunState.Unloading
                        or DieselGeneratorRunState.Cooling
                        or DieselGeneratorRunState.IslandForming
                        or DieselGeneratorRunState.Islanded;
                return new DieselGeneratorSnapshot
                {
                    DeviceId = DeviceId,
                    Name = _config.Name,
                    RunState = _runState,
                    EngineRunning = _engineRunning,
                    StartCompleted = startCompleted,
                    EmergencyStopActive = _alarms.HasFlag(DieselGeneratorAlarm.EmergencyStop),
                    EnableIslandMode = _config.EnableIslandMode,
                    IslandGridForming = _islandGridForming,
                    IslandOverload = _islandOverload,
                    BreakerClosed = _breakerClosed,
                    GridAvailable = _gridAvailable,
                    OutputActivePowerKw = _activeOutputKw,
                    OutputReactivePowerKvar = _reactiveOutputKvar,
                    ActivePowerCommandKw = _activeTargetKw,
                    ReactivePowerCommandKvar = _reactiveTargetKvar,
                    RequestedActivePowerKw = _requestedActiveKw,
                    RequestedReactivePowerKvar = _requestedReactiveKvar,
                    RatedPowerKw = _config.RatedPowerKw,
                    RatedApparentPowerKva = _ratedApparentPowerKva,
                    ActivePowerLimitKw = _maxActivePowerKw,
                    ApparentPowerKva = apparent,
                    PowerFactor = powerFactor,
                    OutputVoltageV = _runState is DieselGeneratorRunState.IslandForming or DieselGeneratorRunState.Islanded
                        ? _islandVoltageV
                        : (_gridAvailable
                            ? _busLineVoltageV
                            : (_engineRunning ? _config.AcNominalLineVoltageV : 0)),
                    GeneratorFrequencyHz = _generatorFrequencyHz,
                    GridPhaseAngleDeg = _gridPhaseAngleDeg,
                    RotorPhaseAngleDeg = _rotorPhaseAngleDeg,
                    PhaseAngleErrorDeg = PhaseAngleErrorDeg(),
                    ActiveEnergyKwh = _activeEnergyKwh,
                    RunningHours = _runningHours,
                    IslandVoltageV = _islandVoltageV,
                    IslandFrequencyHz = _islandFrequencyHz,
                    IslandLossElapsedSec = _islandLossElapsedSec,
                    IslandBuildQualifiedSec = _islandBuildQualifiedSec,
                    IslandLoadPickupDelaySec = _config.IslandLoadPickupDelaySec,
                    IslandLoadPickupIntervalSec = _config.IslandLoadPickupIntervalSec,
                    GridRestoreElapsedSec = _gridRestoreElapsedSec,
                    ReconnectReady = _reconnectReady,
                    IslandDemandActivePowerKw = _islandDemandActiveKw,
                    IslandDemandReactivePowerKvar = _islandDemandReactiveKvar,
                    IslandServedActivePowerKw = _islandServedActiveKw,
                    IslandUnservedActivePowerKw = _islandUnservedActiveKw,
                    OtherGridFormingPresent = _otherGridFormingPresent,
                    SyncQualifiedSec = _syncQualifiedSec,
                    Alarms = _alarms,
                    CloseRequested = _closeRequested
                };
            }
        }

        private void StepStarting(double dt)
        {
            _stateElapsedSec += dt;
            double crankSec = Math.Max(0, _config.StartDelaySec);
            double warmupSec = Math.Max(0, _config.WarmupSec);

            if (!_engineRunning)
            {
                if (_config.StartTimeoutSec > 0
                    && _stateElapsedSec >= _config.StartTimeoutSec - Epsilon
                    && crankSec > _config.StartTimeoutSec + Epsilon)
                {
                    EnterFault(DieselGeneratorAlarm.StartTimeout);
                    return;
                }
                if (_stateElapsedSec >= crankSec - Epsilon)
                    _engineRunning = true;
            }

            if (_engineRunning && _stateElapsedSec >= crankSec + warmupSec - Epsilon)
            {
                _runState = DieselGeneratorRunState.Ready;
                _stateElapsedSec = 0;
                _syncQualifiedSec = 0;
                _closeWaitSec = 0;
                _closeRequested = false;
            }
        }

        private void StepReady(double dt)
        {
            if (!_gridAvailable)
            {
                _closeRequested = false;
                _syncQualifiedSec = 0;
                _closeWaitSec = 0;
                if (_config.EnableIslandMode && !_mainBreakerClosed && !_otherGridFormingPresent)
                {
                    _islandLossElapsedSec += dt;
                    if (_islandLossElapsedSec + Epsilon >= _config.IslandLossConfirmSec)
                    {
                        _alarms |= DieselGeneratorAlarm.GridLost;
                        EnterIslandForming(confirmedLoss: true);
                    }
                }
                else
                {
                    _islandLossElapsedSec = 0;
                }
                return;
            }
            _islandLossElapsedSec = 0;
            if (!_closeRequested)
            {
                _syncQualifiedSec = 0;
                return;
            }

            _closeWaitSec += dt;
            if (IsSyncQualified())
                _syncQualifiedSec += dt;
            else
                _syncQualifiedSec = 0;

            if (_syncQualifiedSec >= Math.Max(0, _config.SyncConfirmSec) - Epsilon)
            {
                _runState = DieselGeneratorRunState.Connected;
                _stateElapsedSec = 0;
                _breakerClosed = true;
                _closeRequested = false;
                _syncQualifiedSec = 0;
                _closeWaitSec = 0;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                return;
            }

            if (_config.SyncTimeoutSec > 0
                && _closeWaitSec >= _config.SyncTimeoutSec - Epsilon)
            {
                _alarms |= DieselGeneratorAlarm.SyncTimeout;
                _closeRequested = false;
                _syncQualifiedSec = 0;
            }
        }

        private void StepConnected(double dt)
        {
            if (!_gridAvailable)
            {
                _closeRequested = false;
                _syncQualifiedSec = 0;
                if (_config.EnableIslandMode && !_mainBreakerClosed)
                {
                    _alarms |= DieselGeneratorAlarm.GridLost;
                    if (_otherGridFormingPresent)
                        EnterIslandedFollowerFromConnected();
                    else
                        EnterIslandForming(confirmedLoss: false);
                    return;
                }
                _breakerClosed = false;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _runState = DieselGeneratorRunState.Cooling;
                _stateElapsedSec = 0;
                _alarms |= DieselGeneratorAlarm.GridLost;
                return;
            }
            _islandLossElapsedSec = 0;

            _stateElapsedSec += dt;
            if (_config.RampKwPerSec > 0)
            {
                double maxDelta = _config.RampKwPerSec * dt;
                _activeOutputKw = MoveToward(_activeOutputKw, _activeTargetKw, maxDelta);
            }
            else
            {
                _activeOutputKw = _activeTargetKw;
            }

            double qCap = ReactiveCapabilityKvar(_activeOutputKw);
            _reactiveOutputKvar = Math.Clamp(_reactiveTargetKvar, -qCap, qCap);
            if (dt > 0)
                _activeEnergyKwh += Math.Max(0, _activeOutputKw) * dt / 3600.0;
        }

        private void StepUnloading(double dt)
        {
            if (!_gridAvailable)
            {
                _breakerClosed = false;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _runState = DieselGeneratorRunState.Cooling;
                _stateElapsedSec = 0;
                _alarms |= DieselGeneratorAlarm.GridLost;
                return;
            }

            _stateElapsedSec += dt;
            double duration = Math.Max(0, _config.UnloadSec);
            if (duration <= Epsilon || _stateElapsedSec >= duration - Epsilon)
            {
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _breakerClosed = false;
                _runState = DieselGeneratorRunState.Cooling;
                _stateElapsedSec = 0;
                return;
            }

            double remaining = Math.Max(0, 1.0 - _stateElapsedSec / duration);
            _activeOutputKw = _unloadStartActiveKw * remaining;
            _reactiveOutputKvar = _unloadStartReactiveKvar * remaining;
        }

        private void StepCooling(double dt)
        {
            _stateElapsedSec += dt;
            if (_stateElapsedSec >= Math.Max(0, _config.CooldownSec) - Epsilon)
            {
                _runState = DieselGeneratorRunState.Stopped;
                _stateElapsedSec = 0;
                _engineRunning = false;
                _breakerClosed = false;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _generatorFrequencyHz = 0;
            }
        }

        private void EnterCooling()
        {
            _breakerClosed = false;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;
            _runState = DieselGeneratorRunState.Cooling;
            _stateElapsedSec = 0;
            ResetIslandRuntime(false);
        }

        private void OpenBreakerToCooling()
        {
            _breakerClosed = false;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;
            _runState = DieselGeneratorRunState.Cooling;
            _stateElapsedSec = 0;
            ResetIslandRuntime(false);
        }

        private void EnterFault(DieselGeneratorAlarm alarm)
        {
            _alarms |= alarm;
            _runState = DieselGeneratorRunState.Fault;
            _stateElapsedSec = 0;
            _engineRunning = false;
            _breakerClosed = false;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;
            _closeRequested = false;
            _syncQualifiedSec = 0;
            _closeWaitSec = 0;
            _generatorFrequencyHz = 0;
            ResetIslandRuntime(false);
        }

        private void ApplyTrip(DieselGeneratorAlarm alarm)
        {
            _alarms |= alarm;
            _runState = DieselGeneratorRunState.Fault;
            _stateElapsedSec = 0;
            _engineRunning = false;
            _breakerClosed = false;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;
            _closeRequested = false;
            _syncQualifiedSec = 0;
            _closeWaitSec = 0;
            _generatorFrequencyHz = 0;
            ResetIslandRuntime(false);
        }

        private void AdvanceAngles(double dt)
        {
            double referenceFrequency = _gridAvailable
                ? _frequencyHz
                : (_utilityAvailable ? _utilityFrequencyHz : 0);
            if (referenceFrequency > 1.0)
                _gridPhaseAngleDeg = NormalizeAngle(_gridPhaseAngleDeg + 360.0 * referenceFrequency * dt);

            if (!_engineRunning)
            {
                _generatorFrequencyHz = 0;
                return;
            }

            if (_runState is DieselGeneratorRunState.IslandForming or DieselGeneratorRunState.Islanded)
            {
                AdvanceIslandAngles(dt);
                return;
            }

            if (_runState == DieselGeneratorRunState.Connected && _gridAvailable)
            {
                _generatorFrequencyHz = _frequencyHz;
                _rotorPhaseAngleDeg = _gridPhaseAngleDeg;
                return;
            }

            if (_runState == DieselGeneratorRunState.Ready
                && _closeRequested
                && _gridAvailable
                && _config.SyncSlipHz > 0
                && _config.SyncPhasePullHzPerDeg > 0)
            {
                double error = PhaseAngleErrorDeg();
                double rate = _config.SyncPhasePullHzPerDeg * 360.0;
                double maxStep = _config.SyncSlipHz * 360.0 * dt;
                double step = Math.Abs(error) * (1.0 - Math.Exp(-rate * dt));
                if (step > maxStep)
                    step = maxStep;
                double direction = Math.Sign(error);
                _rotorPhaseAngleDeg = NormalizeAngle(_rotorPhaseAngleDeg - direction * step);
                _generatorFrequencyHz = dt > 0
                    ? _frequencyHz - direction * step / (360.0 * dt)
                    : _frequencyHz;
                return;
            }

            _generatorFrequencyHz = _config.FrequencyNominalHz;

            _rotorPhaseAngleDeg = NormalizeAngle(
                _rotorPhaseAngleDeg + 360.0 * _generatorFrequencyHz * dt);
        }

        private double PhaseAngleErrorDeg()
        {
            double diff = (_rotorPhaseAngleDeg - _gridPhaseAngleDeg) % 360.0;
            if (diff > 180.0) diff -= 360.0;
            if (diff < -180.0) diff += 360.0;
            return diff;
        }

        private static double NormalizeAngle(double angle)
        {
            if (!double.IsFinite(angle))
                return 0;
            double normalized = angle % 360.0;
            return normalized < 0 ? normalized + 360.0 : normalized;
        }

        private bool IsSyncQualified()
        {
            double nominalV = _config.AcNominalLineVoltageV;
            double vErrorPercent = Math.Abs(_busLineVoltageV - nominalV) / nominalV * 100.0;
            double fError = Math.Abs(_frequencyHz - _config.FrequencyNominalHz);
            double genFreqError = _gridAvailable
                ? Math.Abs(_generatorFrequencyHz - _frequencyHz)
                : double.PositiveInfinity;
            return vErrorPercent <= _config.SyncVoltageTolerancePercent + Epsilon
                && fError <= _config.SyncFrequencyToleranceHz + Epsilon
                && genFreqError <= _config.SyncFrequencyToleranceHz + Epsilon
                && Math.Abs(PhaseAngleErrorDeg()) <= _config.SyncPhaseAngleToleranceDeg + Epsilon;
        }

        private void UpdateEffectiveTargets()
        {
            double p = _requestedActiveKw;
            double q = _requestedReactiveKvar;
            bool overload = false;
            bool reverse = p < -Math.Max(0, _config.ReversePowerAlarmThresholdKw) - Epsilon;

            if (p <= 0)
            {
                p = 0;
            }
            else if (p < _minActivePowerKw)
            {
                p = _minActivePowerKw;
            }
            else if (p > _maxActivePowerKw)
            {
                p = _maxActivePowerKw;
                overload = true;
            }

            double qCap = ReactiveCapabilityKvar(p);
            if (Math.Abs(q) > qCap + Epsilon)
            {
                q = Math.Sign(q) * qCap;
                overload = true;
            }

            _activeTargetKw = p;
            _reactiveTargetKvar = q;
            _alarms &= ~(DieselGeneratorAlarm.Overload | DieselGeneratorAlarm.ReversePower);
            if (overload) _alarms |= DieselGeneratorAlarm.Overload;
            if (reverse) _alarms |= DieselGeneratorAlarm.ReversePower;
        }

        private double ReactiveCapabilityKvar(double activeKw)
        {
            double p = Math.Clamp(activeKw, 0, _ratedApparentPowerKva);
            double squared = _ratedApparentPowerKva * _ratedApparentPowerKva - p * p;
            return squared > 0 ? Math.Sqrt(squared) : 0;
        }

        private static double MoveToward(double current, double target, double maxDelta)
        {
            double diff = target - current;
            if (Math.Abs(diff) <= maxDelta)
                return target;
            return current + Math.Sign(diff) * maxDelta;
        }

        private static void ValidateConfig(DieselGeneratorConfig c)
        {
            static void RequirePositive(double value, string name)
            {
                if (!double.IsFinite(value) || value <= 0)
                    throw new ArgumentOutOfRangeException(name, $"{name} 必须为正有限数值");
            }
            static void RequireNonNegative(double value, string name)
            {
                if (!double.IsFinite(value) || value < 0)
                    throw new ArgumentOutOfRangeException(name, $"{name} 不能为负");
            }

            if (string.IsNullOrWhiteSpace(c.Name))
                throw new ArgumentException("柴发名称不能为空", nameof(c));
            RequirePositive(c.AcNominalLineVoltageV, nameof(c.AcNominalLineVoltageV));
            RequirePositive(c.FrequencyNominalHz, nameof(c.FrequencyNominalHz));
            RequirePositive(c.RatedPowerKw, nameof(c.RatedPowerKw));
            RequirePositive(c.RatedPowerFactor, nameof(c.RatedPowerFactor));
            if (c.RatedPowerFactor > 1)
                throw new ArgumentOutOfRangeException(nameof(c.RatedPowerFactor), "功率因数须在 (0,1] 内");
            RequireNonNegative(c.MinActivePowerKw, nameof(c.MinActivePowerKw));
            RequireNonNegative(Math.Max(0, c.MaxActivePowerKw), nameof(c.MaxActivePowerKw));
            RequireNonNegative(c.StartDelaySec, nameof(c.StartDelaySec));
            RequireNonNegative(c.WarmupSec, nameof(c.WarmupSec));
            RequireNonNegative(c.SyncVoltageTolerancePercent, nameof(c.SyncVoltageTolerancePercent));
            RequireNonNegative(c.SyncFrequencyToleranceHz, nameof(c.SyncFrequencyToleranceHz));
            RequireNonNegative(c.SyncConfirmSec, nameof(c.SyncConfirmSec));
            RequireNonNegative(c.SyncPhaseAngleToleranceDeg, nameof(c.SyncPhaseAngleToleranceDeg));
            RequireNonNegative(c.SyncSlipHz, nameof(c.SyncSlipHz));
            RequireNonNegative(c.SyncPhasePullHzPerDeg, nameof(c.SyncPhasePullHzPerDeg));
            if (!double.IsFinite(c.InitialPhaseAngleDeg))
                throw new ArgumentOutOfRangeException(nameof(c.InitialPhaseAngleDeg), "初始相角须为有限数值");
            RequireNonNegative(c.UnloadSec, nameof(c.UnloadSec));
            RequireNonNegative(c.CooldownSec, nameof(c.CooldownSec));
            RequireNonNegative(c.ReversePowerAlarmThresholdKw, nameof(c.ReversePowerAlarmThresholdKw));
            RequireNonNegative(c.IslandLossConfirmSec, nameof(c.IslandLossConfirmSec));
            RequireNonNegative(c.IslandVoltageRampSec, nameof(c.IslandVoltageRampSec));
            RequireNonNegative(c.IslandVoltageMinPu, nameof(c.IslandVoltageMinPu));
            RequireNonNegative(c.IslandVoltageMaxPu, nameof(c.IslandVoltageMaxPu));
            if (c.IslandVoltageMinPu <= 0 || c.IslandVoltageMaxPu <= c.IslandVoltageMinPu)
                throw new ArgumentOutOfRangeException(nameof(c.IslandVoltageMaxPu), "孤岛建压电压窗口须满足 0 < 下限 < 上限");
            if (!(c.IslandFrequencyMinHz > 0 && c.IslandFrequencyMaxHz > c.IslandFrequencyMinHz))
                throw new ArgumentOutOfRangeException(nameof(c.IslandFrequencyMinHz), "孤岛建压频率窗口无效");
            RequireNonNegative(c.IslandBuildConfirmSec, nameof(c.IslandBuildConfirmSec));
            RequireNonNegative(c.IslandLoadPickupDelaySec, nameof(c.IslandLoadPickupDelaySec));
            RequireNonNegative(c.IslandLoadPickupIntervalSec, nameof(c.IslandLoadPickupIntervalSec));
            RequireNonNegative(c.GridRestoreVoltageMinPu, nameof(c.GridRestoreVoltageMinPu));
            RequireNonNegative(c.GridRestoreVoltageMaxPu, nameof(c.GridRestoreVoltageMaxPu));
            if (c.GridRestoreVoltageMinPu <= 0 || c.GridRestoreVoltageMaxPu <= c.GridRestoreVoltageMinPu)
                throw new ArgumentOutOfRangeException(nameof(c.GridRestoreVoltageMaxPu), "市电恢复电压窗口无效");
            if (!(c.GridRestoreFrequencyMinHz > 0 && c.GridRestoreFrequencyMaxHz > c.GridRestoreFrequencyMinHz))
                throw new ArgumentOutOfRangeException(nameof(c.GridRestoreFrequencyMinHz), "市电恢复频率窗口无效");
            RequireNonNegative(c.GridRestoreConfirmSec, nameof(c.GridRestoreConfirmSec));

            double sn = c.RatedPowerKw / c.RatedPowerFactor;
            double pMax = Math.Min(c.MaxActivePowerKw > 0 ? c.MaxActivePowerKw : c.RatedPowerKw, sn);
            if (c.MinActivePowerKw > pMax)
                throw new ArgumentOutOfRangeException(nameof(c.MinActivePowerKw), "最小有功不能大于最大有功");
        }
    }
}
