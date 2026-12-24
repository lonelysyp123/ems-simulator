using EssSimulator.EssDeviceSimModel.Capabilities;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Sts
{
    /// <summary>
    /// 两路交流电源的单路选择控制器。它只接受每路电源已有的电压、频率和接载许可，
    /// 不负责启动柴发、建立 PCS 孤岛或计算 B 区容量。所有选择、断开和故障锁存都经同一把锁，
    /// 并始终满足“同一时刻最多一路接通”。
    /// </summary>
    public sealed partial class StsDevice : IDeviceCapabilityProvider
    {
        private readonly object _gate = new();
        private readonly StsDeviceConfig _config;
        private readonly StsVoltageProfile _profile;
        private readonly SourceEvaluator _sourceA;
        private readonly SourceEvaluator _sourceB;

        private StsSourceId _preferred;
        private StsSourceId _pending;
        private StsSourceId _active;
        private StsTransitionReason _pendingReason;
        private StsTransitionReason _lastTransitionReason;
        private StsAlarm _alarms;
        private bool _autoTransferEnabled;
        private bool _autoRetransferEnabled;
        private bool _holdOpen;
        private bool _pendingNeedsTransferCount;
        private double _openElapsedSec;
        private double _retransferElapsedSec;
        private double _pendingOpenElapsedSec;
        private long _transferCount;
        private DateTime? _lastTransferSimTime;
        private double? _lastTransferElapsedSec;
        private StsSourceReading _readingA;
        private StsSourceReading _readingB;
        private double _loadActiveKw;
        private double _loadReactiveKvar;

        public StsDevice(
            string deviceId,
            StsDeviceConfig config,
            StsVoltageProfile? profile = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("DeviceId 不能为空", nameof(deviceId));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _profile = profile ?? StsVoltageProfileCatalog.Get(_config.VoltageProfileId);
            if (!string.Equals(_profile.Id, _config.VoltageProfileId, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("设备配置的电压档案与传入档案不一致", nameof(profile));
            _config.Validate(_profile);

            DeviceId = deviceId;
            _preferred = _config.PreferredSource;
            _autoTransferEnabled = _config.AutoTransferEnabled;
            _autoRetransferEnabled = _config.AutoRetransferEnabled;
            _sourceA = new SourceEvaluator(StsSourceId.A);
            _sourceB = new SourceEvaluator(StsSourceId.B);
        }

        public string DeviceId { get; }
        public StsVoltageProfile Profile => _profile;

        /// <summary>
        /// 预测本支路在当前/额定输出电压下向受保护负载供电时，从所选输入源取用的有功和无功。
        /// 有功包含按电流平方折算的导通损耗；用于站级容量准入/预留，不改变设备状态。
        /// </summary>
        public (double ActivePowerKw, double ReactivePowerKvar) PredictInputDemand(
            double loadActivePowerKw,
            double loadReactivePowerKvar,
            double? lineVoltageV = null)
        {
            if (!double.IsFinite(loadActivePowerKw) || !double.IsFinite(loadReactivePowerKvar))
                throw new ArgumentException("受保护负载有功/无功必须为有限值");
            double voltage = lineVoltageV.HasValue && lineVoltageV.Value > 1.0
                ? lineVoltageV.Value : _profile.NominalLineVoltageV;
            var output = AcQuantityConverter.FromLineVoltageAndPower(
                voltage, loadActivePowerKw, loadReactivePowerKvar,
                ThreePhaseConnection.Star, _profile.NominalFrequencyHz);
            double lossKw = 0;
            if (_config.RatedConductionLossKw > 0 && _config.RatedCurrentA > 0)
            {
                double ratio = output.LineCurrentA / _config.RatedCurrentA;
                lossKw = _config.RatedConductionLossKw * ratio * ratio;
            }
            return (loadActivePowerKw + lossKw, loadReactivePowerKvar);
        }

        /// <summary>一次步进同时提交两路读数和下游负载需求。负载值只在输出接通时计为实际功率。</summary>
        public StsSnapshot Step(
            DateTime simTime,
            TimeSpan elapsed,
            StsSourceReading sourceA,
            StsSourceReading sourceB,
            double loadActivePowerKw = 0,
            double loadReactivePowerKvar = 0,
            bool blockExternalClosure = false)
        {
            lock (_gate)
            {
                double dt = elapsed > TimeSpan.Zero ? elapsed.TotalSeconds : 0;
                _readingA = NormalizeReading(sourceA);
                _readingB = NormalizeReading(sourceB);
                _loadActiveKw = double.IsFinite(loadActivePowerKw) ? loadActivePowerKw : 0;
                _loadReactiveKvar = double.IsFinite(loadReactivePowerKvar) ? loadReactivePowerKvar : 0;

                _sourceA.Update(_readingA, _profile, dt);
                _sourceB.Update(_readingB, _profile, dt);

                bool openedThisStep = false;

                if (_active != StsSourceId.None)
                {
                    var activeEvaluator = Evaluator(_active);
                    if (!activeEvaluator.IsQualified)
                    {
                        var lostSource = _active;
                        OpenLocked(StsTransitionReason.AutomaticSourceLost);
                        _alarms |= StsAlarm.ActiveSourceLost;
                        _pending = _autoTransferEnabled ? Other(lostSource) : StsSourceId.None;
                        _pendingReason = StsTransitionReason.AutomaticSourceLost;
                        _pendingNeedsTransferCount = true;
                        _pendingOpenElapsedSec = 0;
                        openedThisStep = true;
                    }
                    else if (_autoTransferEnabled
                        && _autoRetransferEnabled
                        && !_holdOpen
                        && _preferred != StsSourceId.None
                        && _preferred != _active
                        && TargetQualified(_preferred))
                    {
                        _retransferElapsedSec += dt;
                        if (_retransferElapsedSec >= _config.AutoRetransferDelaySec)
                        {
                            OpenLocked(StsTransitionReason.AutomaticRetransfer);
                            _pending = _preferred;
                            _pendingReason = StsTransitionReason.AutomaticRetransfer;
                            _pendingNeedsTransferCount = true;
                            _pendingOpenElapsedSec = 0;
                            _retransferElapsedSec = 0;
                            openedThisStep = true;
                        }
                    }
                    else
                    {
                        _retransferElapsedSec = 0;
                    }
                }

                if (!openedThisStep)
                {
                    if (_active != StsSourceId.None)
                        _openElapsedSec += dt;
                    else
                    {
                        _openElapsedSec += dt;
                        if (_pending != StsSourceId.None)
                            _pendingOpenElapsedSec += dt;
                    }
                }

                if (_active == StsSourceId.None && _state != StsRunState.LockedOut && !blockExternalClosure)
                {
                    if (_pending == StsSourceId.None && _autoTransferEnabled && !_holdOpen)
                        SelectAutomaticSourceLocked();

                    if (_pending != StsSourceId.None
                        && TargetQualified(_pending)
                        && _openElapsedSec >= _profile.MinOpenIntervalSec)
                    {
                        _active = _pending;
                        _state = _active == StsSourceId.A ? StsRunState.OnA : StsRunState.OnB;
                        _pending = StsSourceId.None;
                        _openElapsedSec = 0;
                        _retransferElapsedSec = 0;
                        _lastTransitionReason = _pendingReason;
                        _lastTransferSimTime = simTime;
                        _lastTransferElapsedSec = _pendingOpenElapsedSec;
                        if (_pendingNeedsTransferCount)
                            _transferCount++;
                        _pendingNeedsTransferCount = false;
                        _pendingOpenElapsedSec = 0;
                    }
                }

                return BuildSnapshotLocked();
            }
        }

        /// <summary>
        /// 人工把负载转给目标电源。会同时把目标置为首选，停止自动回切与当前电源竞争；
        /// 目标尚未合格时保持断开等待，可用 <see cref="Open"/> 取消。
        /// </summary>
        public StsCommandResult RequestTransfer(StsSourceId target)
        {
            lock (_gate)
            {
                if (_state == StsRunState.LockedOut)
                    return new(false, "STS 已故障锁存，请先复位");
                if (target is not (StsSourceId.A or StsSourceId.B))
                    return new(false, "目标电源必须是 A 或 B");
                if (_pending == target && _active == StsSourceId.None)
                    return new(true, $"已在等待转到 {target} 电源");
                if (_active == target)
                {
                    _preferred = target;
                    _pending = StsSourceId.None;
                    _holdOpen = false;
                    return new(true, $"当前已由 {target} 电源供电");
                }

                bool hadActiveSource = _active != StsSourceId.None;
                OpenLocked(StsTransitionReason.ManualTransfer);
                _preferred = target;
                _pending = target;
                _pendingReason = StsTransitionReason.ManualTransfer;
                _pendingNeedsTransferCount = hadActiveSource;
                _pendingOpenElapsedSec = 0;
                _retransferElapsedSec = 0;
                _holdOpen = false;
                return new(true, $"已受理转到 {target} 电源，等待目标电源合格并允许接载");
            }
        }

        /// <summary>
        /// 上游供电分区容量不足时的保护性甩负荷：立即断开当前通路，把备用电源设为首选等待，
        /// 不把容量不足伪装成人工转电。备用电源合格并允许接载后仍按先断后合投入。
        /// </summary>
        internal StsCommandResult RequestAutomaticCapacityTransfer(StsSourceId target, string message)
        {
            lock (_gate)
            {
                if (_state == StsRunState.LockedOut)
                    return new(false, "STS 已故障锁存，请先复位");
                if (target is not (StsSourceId.A or StsSourceId.B))
                    return new(false, "目标电源必须是 A 或 B");
                if (_active == StsSourceId.None)
                    return new(false, "STS 当前已断开，无需容量转移");
                if (_active == target)
                    return new(true, $"当前已由 {target} 电源供电");

                OpenLocked(StsTransitionReason.AutomaticCapacityTransfer);
                _preferred = target;
                _pending = target;
                _pendingReason = StsTransitionReason.AutomaticCapacityTransfer;
                _pendingNeedsTransferCount = true;
                _pendingOpenElapsedSec = 0;
                _retransferElapsedSec = 0;
                _holdOpen = false;
                return new(true, message);
            }
        }

        /// <summary>断开并保持断开，直到下一次人工转电或重新使能自动。</summary>
        public StsCommandResult Open()
        {
            lock (_gate)
            {
                if (_state == StsRunState.LockedOut)
                    return new(false, "STS 已故障锁存，请先复位");
                OpenLocked(StsTransitionReason.CommandOpen);
                _holdOpen = true;
                _pending = StsSourceId.None;
                _pendingNeedsTransferCount = false;
                return new(true, "STS 已断开并保持");
            }
        }

        public StsCommandResult SetAutoTransfer(bool enabled)
        {
            lock (_gate)
            {
                if (_state == StsRunState.LockedOut)
                    return new(false, "STS 已故障锁存，请先复位");
                _autoTransferEnabled = enabled;
                if (enabled)
                {
                    _holdOpen = false;
                    _retransferElapsedSec = 0;
                }
                else if (_pending != StsSourceId.None
                    && _pendingReason != StsTransitionReason.ManualTransfer)
                {
                    _pending = StsSourceId.None;
                    _pendingNeedsTransferCount = false;
                }
                return new(true, enabled ? "已使能自动切换" : "已关闭自动切换");
            }
        }

        public StsCommandResult SetAutoRetransfer(bool enabled)
        {
            lock (_gate)
            {
                if (_state == StsRunState.LockedOut)
                    return new(false, "STS 已故障锁存，请先复位");
                _autoRetransferEnabled = enabled;
                _retransferElapsedSec = 0;
                return new(true, enabled ? "已使能自动回切" : "已关闭自动回切");
            }
        }

        /// <summary>故障或急停：立即断开并锁存，需人工复位且不会自动重合。</summary>
        public StsCommandResult Trip(string message = "STS 故障锁存")
        {
            lock (_gate)
            {
                OpenLocked(StsTransitionReason.EmergencyTrip);
                _state = StsRunState.LockedOut;
                _holdOpen = true;
                _pending = StsSourceId.None;
                _pendingNeedsTransferCount = false;
                _alarms |= StsAlarm.EmergencyTrip;
                return new(true, string.IsNullOrWhiteSpace(message) ? "STS 已故障锁存" : message);
            }
        }

        /// <summary>复位锁存，但不自动合闸；复位后仍保持断开，等待人工转电或重新使能自动。</summary>
        public StsCommandResult Reset()
        {
            lock (_gate)
            {
                if (_active != StsSourceId.None && _state != StsRunState.LockedOut)
                    return new(false, "运行中的 STS 不能直接复位，请先断开");
                OpenLocked(StsTransitionReason.Reset);
                _state = StsRunState.Isolated;
                _alarms = StsAlarm.None;
                _holdOpen = true;
                _pending = StsSourceId.None;
                _pendingNeedsTransferCount = false;
                _retransferElapsedSec = 0;
                return new(true, "STS 已复位并保持断开");
            }
        }

        public StsSnapshot GetSnapshot()
        {
            lock (_gate)
                return BuildSnapshotLocked();
        }

        private void SelectAutomaticSourceLocked()
        {
            if (TargetQualified(_preferred))
            {
                _pending = _preferred;
                _pendingReason = StsTransitionReason.InitialSelection;
                _pendingNeedsTransferCount = false;
                _pendingOpenElapsedSec = 0;
                return;
            }

            var other = Other(_preferred);
            if (TargetQualified(other))
            {
                bool afterSourceLoss = _lastTransitionReason == StsTransitionReason.AutomaticSourceLost;
                _pending = other;
                _pendingReason = afterSourceLoss
                    ? StsTransitionReason.AutomaticSourceLost
                    : StsTransitionReason.InitialSelection;
                _pendingNeedsTransferCount = afterSourceLoss;
                _pendingOpenElapsedSec = 0;
            }
        }

        private bool TargetQualified(StsSourceId source)
        {
            var evaluator = Evaluator(source);
            var reading = source == StsSourceId.A ? _readingA : _readingB;
            return evaluator.IsQualified && reading.CanAcceptLoad;
        }

        private SourceEvaluator Evaluator(StsSourceId source) =>
            source == StsSourceId.B ? _sourceB : _sourceA;

        private StsSourceReading Reading(StsSourceId source) =>
            source == StsSourceId.B ? _readingB : _readingA;

        private StsRunState _state;

        private void OpenLocked(StsTransitionReason reason)
        {
            _active = StsSourceId.None;
            _state = StsRunState.Isolated;
            _openElapsedSec = 0;
            _retransferElapsedSec = 0;
            _lastTransitionReason = reason;
        }

        private StsSnapshot BuildSnapshotLocked()
        {
            var activeReading = _active == StsSourceId.None ? default : Reading(_active);
            bool energized = _active != StsSourceId.None && _state != StsRunState.LockedOut;
            double v = energized ? activeReading.LineVoltageV : 0;
            double f = energized ? activeReading.FrequencyHz : 0;
            double p = energized ? _loadActiveKw : 0;
            double q = energized ? _loadReactiveKvar : 0;
            var output = energized
                ? AcQuantityConverter.FromLineVoltageAndPower(
                    v, p, q, ThreePhaseConnection.Star, f)
                : new AcInternalQuantities { Connection = ThreePhaseConnection.Star };
            double loss = 0;
            if (energized && _config.RatedConductionLossKw > 0 && _config.RatedCurrentA > 0)
            {
                double ratio = output.LineCurrentA / _config.RatedCurrentA;
                loss = _config.RatedConductionLossKw * ratio * ratio;
            }

            return new StsSnapshot
            {
                DeviceId = DeviceId,
                Name = _config.Name,
                VoltageProfileId = _profile.Id,
                NominalLineVoltageV = _profile.NominalLineVoltageV,
                PoleCount = _config.ResolvePoleCount(_profile),
                RunState = _state,
                ActiveSource = _active,
                PreferredSource = _preferred,
                PendingSource = _pending,
                AutoTransferEnabled = _autoTransferEnabled,
                AutoRetransferEnabled = _autoRetransferEnabled,
                AutoRetransferDelaySec = _config.AutoRetransferDelaySec,
                HoldOpen = _holdOpen,
                SourceA = _sourceA.Snapshot(_readingA),
                SourceB = _sourceB.Snapshot(_readingB),
                OutputLineVoltageV = v,
                OutputFrequencyHz = f,
                OutputLineCurrentA = output.LineCurrentA,
                OutputActivePowerKw = p,
                OutputReactivePowerKvar = q,
                InputActivePowerKw = p + loss,
                InputReactivePowerKvar = q,
                LossKw = loss,
                RequestedLoadActivePowerKw = _loadActiveKw,
                RequestedLoadReactivePowerKvar = _loadReactiveKvar,
                TransferCount = _transferCount,
                LastTransferSimTime = _lastTransferSimTime,
                LastTransferElapsedSec = _lastTransferElapsedSec,
                LastTransitionReason = _lastTransitionReason,
                Alarms = _alarms,
                OutputAc = output
            };
        }

        private static StsSourceReading NormalizeReading(StsSourceReading reading)
        {
            bool finite = double.IsFinite(reading.LineVoltageV) && double.IsFinite(reading.FrequencyHz);
            bool energized = reading.IsEnergized && finite && reading.LineVoltageV > 0 && reading.FrequencyHz > 0;
            return new StsSourceReading(
                energized,
                finite ? Math.Max(0, reading.LineVoltageV) : 0,
                finite ? Math.Max(0, reading.FrequencyHz) : 0,
                reading.CanAcceptLoad);
        }

        private static StsSourceId Other(StsSourceId source) =>
            source == StsSourceId.A ? StsSourceId.B
            : source == StsSourceId.B ? StsSourceId.A
            : StsSourceId.None;

        private sealed class SourceEvaluator
        {
            public SourceEvaluator(StsSourceId source) => Source = source;

            public StsSourceId Source { get; }
            public bool IsQualified { get; private set; }
            public double QualifyProgressSec { get; private set; }
            public double DropoutProgressSec { get; private set; }

            public void Update(StsSourceReading reading, StsVoltageProfile profile, double dt)
            {
                bool withinQualifyWindow = WithinWindow(reading, profile, useDropout: false);
                bool withinDropoutWindow = WithinWindow(reading, profile, useDropout: true);

                if (IsQualified)
                {
                    QualifyProgressSec = 0;
                    if (withinDropoutWindow)
                    {
                        DropoutProgressSec = 0;
                        return;
                    }

                    DropoutProgressSec += Math.Max(0, dt);
                    if (DropoutProgressSec >= profile.DropoutConfirmSec)
                    {
                        IsQualified = false;
                        DropoutProgressSec = 0;
                        QualifyProgressSec = 0;
                    }
                }
                else
                {
                    DropoutProgressSec = 0;
                    if (!withinQualifyWindow)
                    {
                        QualifyProgressSec = 0;
                        return;
                    }

                    QualifyProgressSec += Math.Max(0, dt);
                    if (QualifyProgressSec >= profile.QualifyConfirmSec)
                    {
                        IsQualified = true;
                        QualifyProgressSec = 0;
                    }
                }
            }

            public StsSourceStatus Snapshot(StsSourceReading reading) => new()
            {
                Source = Source,
                IsEnergized = reading.IsEnergized,
                LineVoltageV = reading.LineVoltageV,
                FrequencyHz = reading.FrequencyHz,
                CanAcceptLoad = reading.CanAcceptLoad,
                IsQualified = IsQualified,
                QualifyProgressSec = QualifyProgressSec,
                DropoutProgressSec = DropoutProgressSec
            };

            private static bool WithinWindow(
                StsSourceReading reading,
                StsVoltageProfile profile,
                bool useDropout)
            {
                if (!reading.IsEnergized
                    || !double.IsFinite(reading.LineVoltageV)
                    || !double.IsFinite(reading.FrequencyHz))
                    return false;

                double vMin = useDropout ? profile.DropoutVoltageMinV : profile.QualifyVoltageMinV;
                double vMax = useDropout ? profile.DropoutVoltageMaxV : profile.QualifyVoltageMaxV;
                double fMin = useDropout ? profile.DropoutFrequencyMinHz : profile.QualifyFrequencyMinHz;
                double fMax = useDropout ? profile.DropoutFrequencyMaxHz : profile.QualifyFrequencyMaxHz;
                return reading.LineVoltageV >= vMin
                    && reading.LineVoltageV <= vMax
                    && reading.FrequencyHz >= fMin
                    && reading.FrequencyHz <= fMax;
            }
        }
    }
}
