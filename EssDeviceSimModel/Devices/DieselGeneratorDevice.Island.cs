using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    public sealed partial class DieselGeneratorDevice
    {
        private bool _mainBreakerClosed;
        private bool _utilityAvailable;
        private double _utilityVoltagePu;
        private double _utilityFrequencyHz;
        private bool _otherGridFormingPresent;
        private bool _islandGridForming;
        private double _islandVoltageV;
        private double _islandFrequencyHz;
        private double _islandLossElapsedSec;
        private double _islandBuildElapsedSec;
        private double _islandBuildQualifiedSec;
        private double _gridRestoreElapsedSec;
        private double _islandDemandActiveKw;
        private double _islandDemandReactiveKvar;
        private double _islandServedActiveKw;
        private double _islandUnservedActiveKw;
        private bool _islandOverload;
        private bool _reconnectReady;
        private bool _reconnectRequested;

        /// <summary>当前是否由柴发单独承担孤岛 V/f 母线；PCS 构网已占用时始终为 false。</summary>
        public bool IslandGridForming
        {
            get { lock (_gate) return _islandGridForming; }
        }

        /// <summary>是否处于可向母线注入 V/f 的孤岛建压/带载状态（电压尚未建立时返回 false）。</summary>
        public bool TryGetIslandVoltageInjection(out double lineVoltageV, out double frequencyHz)
        {
            lock (_gate)
            {
                lineVoltageV = 0;
                frequencyHz = 0;
                if (!_islandGridForming
                    || _runState is not (DieselGeneratorRunState.IslandForming or DieselGeneratorRunState.Islanded)
                    || _islandVoltageV <= 1.0)
                    return false;

                lineVoltageV = _islandVoltageV;
                frequencyHz = _islandFrequencyHz > 1.0 ? _islandFrequencyHz : _config.FrequencyNominalHz;
                return true;
            }
        }

        /// <summary>供流体采样/电压源读取当前岛侧输出，不改变状态。</summary>
        public double IslandOutputVoltageV
        {
            get { lock (_gate) return _islandVoltageV; }
        }

        public double IslandOutputFrequencyHz
        {
            get { lock (_gate) return _islandFrequencyHz; }
        }

        /// <summary>每周期由站级协调器告知当前是否有 PCS 正在构网，作为唯一 V/f 源仲裁输入。</summary>
        public void SetExternalGridFormingPresence(bool present)
        {
            lock (_gate) _otherGridFormingPresent = present;
        }

        /// <summary>
        /// 站级负荷控制器汇总本周期的可供电负荷需求（含站用电与已承诺的 STS 负载）。
        /// 孤岛 V/f 模式下发电机实际出力跟随该需求并检查容量，不再使用并网 PQ 设定值。
        /// </summary>
        public void SetIslandLoadDemand(double activePowerKw, double reactivePowerKvar)
        {
            if (!double.IsFinite(activePowerKw) || !double.IsFinite(reactivePowerKvar))
                return;
            lock (_gate)
            {
                _islandDemandActiveKw = Math.Max(0, activePowerKw);
                _islandDemandReactiveKvar = reactivePowerKvar;
                if (_runState == DieselGeneratorRunState.Islanded && _islandGridForming)
                    ApplyIslandDemandToOutput();
            }
        }

        /// <summary>受控恢复并网：仅在市电已稳定恢复且同期条件满足时受理，主断由站级在下周期合闸。</summary>
        public bool TryRequestGridReconnect(out string message)
        {
            lock (_gate)
            {
                if (_runState != DieselGeneratorRunState.Islanded)
                {
                    message = "仅在孤岛带载状态可请求恢复并网";
                    return false;
                }
                if (!_islandGridForming)
                {
                    message = "当前孤岛由其他构网源维持，不能由柴发发起主断回并";
                    return false;
                }
                if (!_reconnectReady)
                {
                    message = $"市电恢复/同期尚未满足（恢复确认 {_gridRestoreElapsedSec:0.0}/{_config.GridRestoreConfirmSec:0.0} s，相角差 {PhaseAngleErrorDeg():0.0}°）";
                    return false;
                }
                _reconnectRequested = true;
                message = "恢复并网请求已受理，等待站级合主断";
                return true;
            }
        }

        /// <summary>站级协调器消费一次合主断请求；返回 true 时由站级执行主断合闸。</summary>
        public bool ConsumeGridReconnectRequest()
        {
            lock (_gate)
            {
                if (!_reconnectRequested)
                    return false;
                _reconnectRequested = false;
                return _runState == DieselGeneratorRunState.Islanded
                    && _islandGridForming
                    && _reconnectReady;
            }
        }

        private void EnterIslandForming(bool confirmedLoss)
        {
            _closeRequested = false;
            _syncQualifiedSec = 0;
            _closeWaitSec = 0;
            _breakerClosed = false;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;
            _runState = DieselGeneratorRunState.IslandForming;
            _stateElapsedSec = 0;
            _islandGridForming = !_otherGridFormingPresent;
            _islandVoltageV = 0;
            _islandFrequencyHz = _config.FrequencyNominalHz;
            _islandLossElapsedSec = confirmedLoss ? _config.IslandLossConfirmSec : 0;
            _islandBuildElapsedSec = 0;
            _islandBuildQualifiedSec = 0;
            _gridRestoreElapsedSec = 0;
            _reconnectReady = false;
            _reconnectRequested = false;
        }

        private void EnterIslandedFollowerFromConnected()
        {
            _closeRequested = false;
            _syncQualifiedSec = 0;
            _closeWaitSec = 0;
            _runState = DieselGeneratorRunState.Islanded;
            _stateElapsedSec = 0;
            _islandGridForming = false;
            _islandVoltageV = _busLineVoltageV > 1.0 ? _busLineVoltageV : _config.AcNominalLineVoltageV;
            _islandFrequencyHz = _frequencyHz > 1.0 ? _frequencyHz : _config.FrequencyNominalHz;
            _islandLossElapsedSec = _config.IslandLossConfirmSec;
            _gridRestoreElapsedSec = 0;
            _reconnectReady = false;
            _reconnectRequested = false;
        }

        private void StepIslandForming(double dt)
        {
            _stateElapsedSec += dt;
            if (_mainBreakerClosed)
            {
                // 建压途中主断恢复，本机仍分闸，回到待并网；不自动冲击合闸。
                ResetIslandRuntime(true);
                _runState = DieselGeneratorRunState.Ready;
                _stateElapsedSec = 0;
                _alarms |= DieselGeneratorAlarm.GridLost;
                return;
            }

            _islandLossElapsedSec += dt;
            if (_islandLossElapsedSec + Epsilon < _config.IslandLossConfirmSec)
                return;

            if (!_islandGridForming)
            {
                // 其他构网源在隔离窗口内出现：取消柴发构网，等待人工同期合闸。
                ResetIslandRuntime(true);
                _runState = DieselGeneratorRunState.Ready;
                _stateElapsedSec = 0;
                _alarms |= DieselGeneratorAlarm.GridLost;
                return;
            }

            _islandBuildElapsedSec += dt;
            double ramp = Math.Max(0, _config.IslandVoltageRampSec);
            double fraction = ramp <= Epsilon ? 1.0 : Math.Clamp(_islandBuildElapsedSec / ramp, 0, 1);
            _islandVoltageV = _config.AcNominalLineVoltageV * fraction;
            _islandFrequencyHz = _config.FrequencyNominalHz;
            _generatorFrequencyHz = _islandFrequencyHz;
            _activeOutputKw = 0;
            _reactiveOutputKvar = 0;

            double vPu = _islandVoltageV / Math.Max(_config.AcNominalLineVoltageV, Epsilon);
            bool qualified = fraction >= 1.0 - Epsilon
                && vPu >= _config.IslandVoltageMinPu - Epsilon
                && vPu <= _config.IslandVoltageMaxPu + Epsilon
                && _islandFrequencyHz >= _config.IslandFrequencyMinHz - Epsilon
                && _islandFrequencyHz <= _config.IslandFrequencyMaxHz + Epsilon;
            if (qualified)
                _islandBuildQualifiedSec += dt;
            else
                _islandBuildQualifiedSec = 0;

            if (_islandBuildQualifiedSec + Epsilon >= _config.IslandBuildConfirmSec)
            {
                _runState = DieselGeneratorRunState.Islanded;
                _stateElapsedSec = 0;
                _breakerClosed = true;
                _islandBuildQualifiedSec = 0;
                _gridRestoreElapsedSec = 0;
                _reconnectReady = false;
                ApplyIslandDemandToOutput();
            }
        }

        private void StepIslanded(double dt)
        {
            if (_mainBreakerClosed && _gridAvailable)
            {
                // 主断重新合上：恢复并网 PQ 模式，保留当前出力作为软起点。
                _runState = DieselGeneratorRunState.Connected;
                _stateElapsedSec = 0;
                _closeRequested = false;
                _syncQualifiedSec = 0;
                _islandGridForming = false;
                _islandVoltageV = 0;
                _islandFrequencyHz = 0;
                _gridRestoreElapsedSec = 0;
                _reconnectReady = false;
                _reconnectRequested = false;
                _islandOverload = false;
                _islandServedActiveKw = 0;
                _islandUnservedActiveKw = 0;
                _generatorFrequencyHz = _frequencyHz;
                _rotorPhaseAngleDeg = _gridPhaseAngleDeg;
                UpdateEffectiveTargets();
                return;
            }

            _stateElapsedSec += dt;
            if (_islandGridForming)
            {
                ApplyIslandDemandToOutput();
                if (dt > 0)
                    _activeEnergyKwh += Math.Max(0, _activeOutputKw) * dt / 3600.0;
                UpdateGridReconnectReadiness(dt);
                return;
            }

            if (!_otherGridFormingPresent)
            {
                // 原构网源退出且母线上没有第二台 V/f：先分闸脱离，再按失电确认规则接管建压。
                _breakerClosed = false;
                _activeOutputKw = 0;
                _reactiveOutputKvar = 0;
                _runState = DieselGeneratorRunState.IslandForming;
                _stateElapsedSec = 0;
                _islandGridForming = true;
                _islandVoltageV = 0;
                _islandFrequencyHz = _config.FrequencyNominalHz;
                _islandLossElapsedSec = _config.IslandLossConfirmSec;
                _islandBuildElapsedSec = 0;
                _islandBuildQualifiedSec = 0;
                _gridRestoreElapsedSec = 0;
                _reconnectReady = false;
                return;
            }

            // 其他构网源维持母线时柴发只做跟网 PQ，按并网设定爬坡。
            if (_config.RampKwPerSec > 0)
                _activeOutputKw = MoveToward(_activeOutputKw, _activeTargetKw, _config.RampKwPerSec * dt);
            else
                _activeOutputKw = _activeTargetKw;
            double qCap = ReactiveCapabilityKvar(_activeOutputKw);
            _reactiveOutputKvar = Math.Clamp(_reactiveTargetKvar, -qCap, qCap);
            if (dt > 0)
                _activeEnergyKwh += Math.Max(0, _activeOutputKw) * dt / 3600.0;
        }

        private void ApplyIslandDemandToOutput()
        {
            double p = Math.Max(0, _islandDemandActiveKw);
            double q = _islandDemandReactiveKvar;
            double pLimit = _maxActivePowerKw;
            double sLimit = _ratedApparentPowerKva;
            bool overload = p > pLimit + Epsilon
                || Math.Sqrt(p * p + q * q) > sLimit + Epsilon;
            double servedP = Math.Min(p, pLimit);
            double qCap = ReactiveCapabilityKvar(servedP);
            double servedQ = Math.Clamp(q, -qCap, qCap);
            _islandOverload = overload;
            _islandServedActiveKw = servedP;
            _islandUnservedActiveKw = Math.Max(0, p - servedP);
            _activeOutputKw = servedP;
            _reactiveOutputKvar = servedQ;
            if (overload)
                _alarms |= DieselGeneratorAlarm.Overload;
            else
                _alarms &= ~DieselGeneratorAlarm.Overload;
        }

        private void UpdateGridReconnectReadiness(double dt)
        {
            bool gridWindow = _utilityVoltagePu >= _config.GridRestoreVoltageMinPu - Epsilon
                && _utilityVoltagePu <= _config.GridRestoreVoltageMaxPu + Epsilon
                && _utilityFrequencyHz >= _config.GridRestoreFrequencyMinHz - Epsilon
                && _utilityFrequencyHz <= _config.GridRestoreFrequencyMaxHz + Epsilon;
            if (gridWindow)
                _gridRestoreElapsedSec += dt;
            else
                _gridRestoreElapsedSec = 0;

            _reconnectReady = gridWindow
                && _gridRestoreElapsedSec + Epsilon >= _config.GridRestoreConfirmSec
                && Math.Abs(_generatorFrequencyHz - _utilityFrequencyHz) <= _config.SyncFrequencyToleranceHz + Epsilon
                && Math.Abs(PhaseAngleErrorDeg()) <= _config.SyncPhaseAngleToleranceDeg + Epsilon;
            if (_reconnectReady && _config.AutoReconnectOnGridRestore)
                _reconnectRequested = true;
        }

        private void AdvanceIslandAngles(double dt)
        {
            if (_runState == DieselGeneratorRunState.Islanded && _islandGridForming)
            {
                if (_utilityAvailable && _config.SyncSlipHz > 0 && _config.SyncPhasePullHzPerDeg > 0)
                {
                    double error = PhaseAngleErrorDeg();
                    double rate = _config.SyncPhasePullHzPerDeg * 360.0;
                    double maxStep = _config.SyncSlipHz * 360.0 * dt;
                    double step = Math.Abs(error) * (1.0 - Math.Exp(-rate * dt));
                    if (step > maxStep)
                        step = maxStep;
                    double direction = Math.Sign(error);
                    _rotorPhaseAngleDeg = NormalizeAngle(_rotorPhaseAngleDeg - direction * step);
                    _generatorFrequencyHz = dt > 0 && _utilityFrequencyHz > 1.0
                        ? _utilityFrequencyHz - direction * step / (360.0 * dt)
                        : _islandFrequencyHz;
                    _islandFrequencyHz = _generatorFrequencyHz;
                    return;
                }

                _islandFrequencyHz = _config.FrequencyNominalHz;
                _generatorFrequencyHz = _islandFrequencyHz;
                _rotorPhaseAngleDeg = NormalizeAngle(
                    _rotorPhaseAngleDeg + 360.0 * _generatorFrequencyHz * dt);
                return;
            }

            _generatorFrequencyHz = _runState == DieselGeneratorRunState.IslandForming
                ? (_islandFrequencyHz > 1.0 ? _islandFrequencyHz : _config.FrequencyNominalHz)
                : (_frequencyHz > 1.0 ? _frequencyHz : _config.FrequencyNominalHz);
            _rotorPhaseAngleDeg = NormalizeAngle(
                _rotorPhaseAngleDeg + 360.0 * _generatorFrequencyHz * dt);
        }

        private void ResetIslandRuntime(bool restoreGridFollowingAlarms)
        {
            _islandGridForming = false;
            _islandVoltageV = 0;
            _islandFrequencyHz = 0;
            _islandLossElapsedSec = 0;
            _islandBuildElapsedSec = 0;
            _islandBuildQualifiedSec = 0;
            _gridRestoreElapsedSec = 0;
            _islandDemandActiveKw = 0;
            _islandDemandReactiveKvar = 0;
            _islandServedActiveKw = 0;
            _islandUnservedActiveKw = 0;
            _islandOverload = false;
            _reconnectReady = false;
            _reconnectRequested = false;
            if (restoreGridFollowingAlarms)
                UpdateEffectiveTargets();
        }
    }
}
