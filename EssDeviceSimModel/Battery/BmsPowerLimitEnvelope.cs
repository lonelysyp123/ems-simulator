using System;
using System.Collections.Generic;
using System.Linq;
using EssSimulator.Configuration;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    /// <summary>BMS 对直流侧执行的充放电功率/电流安全包络；正值为放电，负值为充电。</summary>
    public readonly record struct BmsPowerLimitEnvelope(
        double MaxChargePowerKw,
        double MaxDischargePowerKw,
        double MaxChargeCurrentA,
        double MaxDischargeCurrentA)
    {
        public static BmsPowerLimitEnvelope Zero => new(0, 0, 0, 0);

        public double ClampActivePowerKw(double activePowerKw) =>
            Math.Clamp(activePowerKw, -Math.Max(0, MaxChargePowerKw), Math.Max(0, MaxDischargePowerKw));
    }

    /// <summary>单簇 BMS 限值结果（含用于回滞锁存的约束状态）。</summary>
    public sealed class BmsClusterLimit
    {
        public double MaxChargePowerKw { get; init; }
        public double MaxDischargePowerKw { get; init; }
        public double MaxChargeCurrentA { get; init; }
        public double MaxDischargeCurrentA { get; init; }
        public BmsLimitReason ChargeReason { get; init; }
        public BmsLimitReason DischargeReason { get; init; }
        public double Soc { get; init; }
        public double MaxCellOpenCircuitVoltage { get; init; }
        public double MinCellOpenCircuitVoltage { get; init; }
        public bool ChargeSocLatched { get; init; }
        public bool ChargeVoltageLatched { get; init; }
        public bool DischargeSocLatched { get; init; }
        public bool DischargeVoltageLatched { get; init; }

        public static BmsClusterLimit Zero(BmsLimitReason reason = BmsLimitReason.Normal) => new()
        {
            ChargeReason = reason,
            DischargeReason = reason
        };
    }

    /// <summary>
    /// BMS 每个物理步计算一次的限值快照：DTO 四个点位与 PCS 可执行包络共用同一份结果。
    /// </summary>
    public sealed class BmsLimitSnapshot
    {
        public static BmsLimitSnapshot Zero { get; } = new()
        {
            Envelope = BmsPowerLimitEnvelope.Zero,
            Clusters = Array.Empty<BmsClusterLimit>(),
            Reason = BmsLimitReason.Normal,
            FaultBlocked = false,
            PowerBasis = BmsPowerBasis.Ac,
            Timestamp = default
        };

        public BmsPowerLimitEnvelope Envelope { get; init; } = BmsPowerLimitEnvelope.Zero;
        public IReadOnlyList<BmsClusterLimit> Clusters { get; init; } = Array.Empty<BmsClusterLimit>();
        public BmsLimitReason Reason { get; init; }
        /// <summary>保护故障或 PCS 断链导致的可执行包络封锁（PCS 立即零输出并锁存到新指令）。</summary>
        public bool FaultBlocked { get; init; }
        public BmsPowerBasis PowerBasis { get; init; }
        public DateTime Timestamp { get; init; }
    }

    /// <summary>
    /// 从电池堆物理状态计算与 BMS DTO 相同口径的限值快照/可执行功率包络。
    /// 支持三种口径：
    /// - LegacyLoadVoltage：历史带载端电压降额（会受瞬时电流反馈，保留作对比）；
    /// - EquilibriumOcv：平衡开路电压降额（已修复振荡的上一版）；
    /// - PredictiveSop：SOC/温度查表电流约束下，用候选电流预测端电压求解允许电流与功率。
    /// 约束按簇独立求值后求和；保护故障/未连接时返回零包络并标记 FaultBlocked。
    /// </summary>
    public static class BmsPowerLimitEnvelopeEvaluator
    {
        public const double DefaultMaxChargeRate = 0.5;

        /// <summary>兼容旧调用的包络入口（按当前运行时配置计算，不做恢复速率滤波）。</summary>
        public static BmsPowerLimitEnvelope Evaluate(
            BatteryRackSimulator rack,
            double maxChargeRate = DefaultMaxChargeRate)
        {
            ArgumentNullException.ThrowIfNull(rack);
            return EvaluateSnapshot(rack, BmsLimitRuntime.Active, previous: null, elapsed: default,
                maxChargeRateOverride: maxChargeRate).Envelope;
        }

        /// <summary>
        /// 计算限值快照。previous 为上一拍已应用快照，用于 SOC/电压回滞锁存与恢复速率限制；
        /// elapsed 为本拍仿真步长。
        /// </summary>
        public static BmsLimitSnapshot EvaluateSnapshot(
            BatteryRackSimulator rack,
            BmsLimitConfig? config = null,
            BmsLimitSnapshot? previous = null,
            TimeSpan elapsed = default,
            double? maxChargeRateOverride = null)
        {
            ArgumentNullException.ThrowIfNull(rack);
            config ??= BmsLimitRuntime.Active;

            var state = rack.GetRackState();
            var rackCfg = rack.GetRackConfig();
            var clusterCfg = rackCfg?.ClusterConfig;
            var basis = config.PowerBasis;

            if (state?.ClusterStates == null || clusterCfg == null || !state.IsPcsLinked || state.IsFault != 0)
            {
                bool unlinked = state?.IsPcsLinked != true;
                var reason = unlinked ? BmsLimitReason.Unlinked : BmsLimitReason.Fault;
                var zeroClusters = state?.ClusterStates?.Select(_ => BmsClusterLimit.Zero(reason)).ToList()
                                   ?? new List<BmsClusterLimit>();
                return new BmsLimitSnapshot
                {
                    Envelope = BmsPowerLimitEnvelope.Zero,
                    Clusters = zeroClusters,
                    Reason = reason,
                    FaultBlocked = true,
                    PowerBasis = basis,
                    Timestamp = state?.Timestamp ?? default
                };
            }

            double maxRate = maxChargeRateOverride ?? config.DefaultMaxRate;
            if (!double.IsFinite(maxRate) || maxRate <= 0)
            {
                return new BmsLimitSnapshot
                {
                    Envelope = BmsPowerLimitEnvelope.Zero,
                    Clusters = state.ClusterStates.Select(_ => BmsClusterLimit.Zero()).ToList(),
                    Reason = BmsLimitReason.Normal,
                    FaultBlocked = false,
                    PowerBasis = basis,
                    Timestamp = state.Timestamp
                };
            }

            var pack = clusterCfg.PackConfig;
            var deratingCfg = BmsCurrentLimitDerating.Active ?? new BmsCurrentLimitDeratingConfig();
            bool deratingEnabled = deratingCfg.Enabled;
            bool usePrevious = previous != null && !previous.FaultBlocked;
            double dt = Math.Max(0, elapsed.TotalSeconds);
            double horizon = Math.Max(0, config.PredictionHorizonSec);
            double maxRecoveryKw = config.MaxRecoveryKwPerSec;
            double maxRecoveryA = config.MaxRecoveryAPerSec;

            double clusterEnergyKwh = Math.Max(0, clusterCfg.PackCount)
                * Math.Max(0, pack.SeriesCount)
                * Math.Max(0, pack.ParallelCount)
                * Math.Max(0, pack.NominalVoltage)
                * Math.Max(0, pack.NominalCapacity) / 1000.0;
            double basePowerKw = clusterEnergyKwh * maxRate;

            double cellCapacityAh = pack.NominalCapacity > 0
                ? pack.NominalCapacity
                : pack.CellModel?.NominalCapacityAh ?? 0;
            double baseCurrentA = Math.Max(0, cellCapacityAh) * maxRate * Math.Max(1, pack.ParallelCount);

            var clusterLimits = new List<BmsClusterLimit>(state.ClusterStates.Count);
            double totalChargePowerKw = 0, totalDischargePowerKw = 0;
            double totalChargeCurrentA = 0, totalDischargeCurrentA = 0;
            var reasons = new HashSet<BmsLimitReason>();

            for (int i = 0; i < state.ClusterStates.Count; i++)
            {
                var cluster = state.ClusterStates[i];
                if (cluster == null)
                {
                    clusterLimits.Add(BmsClusterLimit.Zero());
                    continue;
                }

                double soc = cluster.AvgPackSOC;
                float? maxCellT = null, minCellT = null;
                double maxLoadedV = 0, minLoadedV = 0;
                double maxOcv = 0, minOcv = 0;

                if (cluster.EquivalentCells)
                {
                    maxCellT = minCellT = (float)cluster.EquivalentCellTemp;
                    maxLoadedV = minLoadedV = cluster.EquivalentCellVoltage;
                    maxOcv = minOcv = cluster.EquivalentCellOpenCircuitVoltage > 0
                        ? cluster.EquivalentCellOpenCircuitVoltage
                        : cluster.EquivalentCellVoltage;
                }
                else if (cluster.PackStates != null && cluster.PackStates.Count > 0)
                {
                    maxCellT = cluster.PackStates.Max(p => (float)p.MaxCellTemp);
                    minCellT = cluster.PackStates.Min(p => (float)p.MinCellTemp);
                    maxLoadedV = cluster.PackStates.Max(p => p.MaxCellVoltage);
                    minLoadedV = cluster.PackStates.Min(p => p.MinCellVoltage);
                    maxOcv = cluster.PackStates.Max(p => p.MaxCellOpenCircuitVoltage > 0
                        ? p.MaxCellOpenCircuitVoltage : p.MaxCellVoltage);
                    minOcv = cluster.PackStates.Min(p => p.MinCellOpenCircuitVoltage > 0
                        ? p.MinCellOpenCircuitVoltage : p.MinCellVoltage);
                }

                var prevCluster = usePrevious && previous!.Clusters != null && i < previous.Clusters.Count
                    ? previous.Clusters[i]
                    : null;

                double chargePowerRaw, dischargePowerRaw, chargeCurrentRaw, dischargeCurrentRaw;
                BmsLimitReason chargeReason = BmsLimitReason.Normal;
                BmsLimitReason dischargeReason = BmsLimitReason.Normal;
                bool chargeSocLatched = false, chargeVoltageLatched = false;
                bool dischargeSocLatched = false, dischargeVoltageLatched = false;

                bool usePredictive = config.Mode == BmsLimitMode.PredictiveSop;
                bool useEquilibrium = config.Mode == BmsLimitMode.EquilibriumOcv;
                var clusterSim = i < rack._clusters.Count ? rack._clusters[i] : null;

                if (usePredictive && clusterSim == null)
                {
                    // 状态与物理簇数量不一致时退回稳定 OCV 口径，避免误报可用功率。
                    usePredictive = false;
                    useEquilibrium = true;
                }

                if (!usePredictive)
                {
                    double maxCellV = useEquilibrium
                        ? (maxOcv > 0 ? maxOcv : maxLoadedV)
                        : maxLoadedV;
                    double minCellV = useEquilibrium
                        ? (minOcv > 0 ? minOcv : minLoadedV)
                        : minLoadedV;

                    float chargeFactor = BmsCurrentLimitDerating.ChargeLimitFactor(
                        (float)soc, minCellT, maxCellT, (float)maxCellV, 1f, deratingCfg);
                    float dischargeFactor = BmsCurrentLimitDerating.DischargeLimitFactor(
                        (float)soc, minCellT, maxCellT, (float)minCellV, 1f, deratingCfg);
                    chargePowerRaw = basePowerKw * Math.Clamp(chargeFactor, 0f, 1f);
                    dischargePowerRaw = basePowerKw * Math.Clamp(dischargeFactor, 0f, 1f);

                    double voltageBasis = useEquilibrium && cluster.TotalOpenCircuitVoltage > 1
                        ? cluster.TotalOpenCircuitVoltage
                        : cluster.TotalVoltage;
                    chargeCurrentRaw = voltageBasis > 1 ? chargePowerRaw * 1000 / voltageBasis : 0;
                    dischargeCurrentRaw = voltageBasis > 1 ? dischargePowerRaw * 1000 / voltageBasis : 0;

                    chargeReason = ClassifyFactorReason(chargeFactor, soc, deratingCfg);
                    dischargeReason = ClassifyFactorReason(dischargeFactor, soc, deratingCfg);
                }
                else
                {
                    // ── 预测型 SOP：SOC/温度查表电流约束 + 候选电流预测端电压约束 ──
                    float socFCharge = deratingEnabled
                        ? BmsCurrentLimitDerating.ChargeSocFactor((float)soc, deratingCfg) : 1f;
                    float tempFCharge = deratingEnabled
                        ? BmsCurrentLimitDerating.ChargeTempFactor(minCellT, maxCellT, deratingCfg) : 1f;
                    float socFDischarge = deratingEnabled
                        ? BmsCurrentLimitDerating.DischargeSocFactor((float)soc, deratingCfg) : 1f;
                    float tempFDischarge = deratingEnabled
                        ? BmsCurrentLimitDerating.DischargeTempFactor(minCellT, maxCellT, deratingCfg) : 1f;

                    // 硬截止回滞：先锁存，达到回差后才解除。
                    chargeSocLatched = prevCluster?.ChargeSocLatched ?? false;
                    chargeVoltageLatched = prevCluster?.ChargeVoltageLatched ?? false;
                    dischargeSocLatched = prevCluster?.DischargeSocLatched ?? false;
                    dischargeVoltageLatched = prevCluster?.DischargeVoltageLatched ?? false;

                    if (deratingEnabled)
                    {
                        if (soc >= deratingCfg.ChargeSocZeroAt)
                            chargeSocLatched = true;
                        else if (chargeSocLatched && soc <= deratingCfg.ChargeSocZeroAt - Math.Max(0, config.SocHysteresis))
                            chargeSocLatched = false;

                        if (soc <= deratingCfg.DischargeSocZeroAt)
                            dischargeSocLatched = true;
                        else if (dischargeSocLatched && soc >= deratingCfg.DischargeSocZeroAt + Math.Max(0, config.SocHysteresis))
                            dischargeSocLatched = false;

                        if (maxOcv >= deratingCfg.ChargeVoltageEndV)
                            chargeVoltageLatched = true;
                        else if (chargeVoltageLatched && maxOcv <= deratingCfg.ChargeVoltageEndV - Math.Max(0, config.VoltageHysteresisV))
                            chargeVoltageLatched = false;

                        if (minOcv <= deratingCfg.DischargeVoltageEndV)
                            dischargeVoltageLatched = true;
                        else if (dischargeVoltageLatched && minOcv >= deratingCfg.DischargeVoltageEndV + Math.Max(0, config.VoltageHysteresisV))
                            dischargeVoltageLatched = false;
                    }

                    double chargeTableA = chargeSocLatched || chargeVoltageLatched
                        ? 0 : baseCurrentA * Math.Clamp(Math.Min(socFCharge, tempFCharge), 0f, 1f);
                    double dischargeTableA = dischargeSocLatched || dischargeVoltageLatched
                        ? 0 : baseCurrentA * Math.Clamp(Math.Min(socFDischarge, tempFDischarge), 0f, 1f);

                    // 充电：预测最高单体电压，二分求满足 I <= I_table × 电压因子的最大电流。
                    double chargeI = 0;
                    float finalChargeVf = 1f;
                    if (chargeTableA > 1e-9)
                    {
                        double lo = 0, hi = chargeTableA;
                        for (int k = 0; k < 64; k++)
                        {
                            double mid = (lo + hi) * 0.5;
                            var pred = clusterSim!.PredictVoltage(mid, horizon);
                            float vf = deratingEnabled
                                ? BmsCurrentLimitDerating.ChargeVoltageFactor((float)pred.MaxCellVoltage, deratingCfg)
                                : 1f;
                            double allowed = chargeTableA * Math.Clamp(vf, 0f, 1f);
                            if (mid <= allowed) lo = mid; else hi = mid;
                        }
                        chargeI = lo;
                        var finalPred = clusterSim!.PredictVoltage(chargeI, horizon);
                        finalChargeVf = deratingEnabled
                            ? BmsCurrentLimitDerating.ChargeVoltageFactor((float)finalPred.MaxCellVoltage, deratingCfg)
                            : 1f;
                        chargePowerRaw = chargeI * Math.Max(0, finalPred.TotalVoltage) / 1000.0;
                    }
                    else
                    {
                        chargePowerRaw = 0;
                    }
                    chargeCurrentRaw = chargeI;
                    chargeReason = ResolveReason(socFCharge, tempFCharge, finalChargeVf,
                        chargeSocLatched, chargeVoltageLatched);

                    // 放电：预测最低单体电压。
                    double dischargeI = 0;
                    float finalDischargeVf = 1f;
                    if (dischargeTableA > 1e-9)
                    {
                        double lo = 0, hi = dischargeTableA;
                        for (int k = 0; k < 64; k++)
                        {
                            double mid = (lo + hi) * 0.5;
                            var pred = clusterSim!.PredictVoltage(-mid, horizon);
                            float vf = deratingEnabled
                                ? BmsCurrentLimitDerating.DischargeVoltageFactor((float)pred.MinCellVoltage, deratingCfg)
                                : 1f;
                            double allowed = dischargeTableA * Math.Clamp(vf, 0f, 1f);
                            if (mid <= allowed) lo = mid; else hi = mid;
                        }
                        dischargeI = lo;
                        var finalPred = clusterSim!.PredictVoltage(-dischargeI, horizon);
                        finalDischargeVf = deratingEnabled
                            ? BmsCurrentLimitDerating.DischargeVoltageFactor((float)finalPred.MinCellVoltage, deratingCfg)
                            : 1f;
                        dischargePowerRaw = dischargeI * Math.Max(0, finalPred.TotalVoltage) / 1000.0;
                    }
                    else
                    {
                        dischargePowerRaw = 0;
                    }
                    dischargeCurrentRaw = dischargeI;
                    dischargeReason = ResolveReason(socFDischarge, tempFDischarge, finalDischargeVf,
                        dischargeSocLatched, dischargeVoltageLatched);
                }

                // 恢复方向限速、降额方向立即生效（保护优先）。
                double chargePower = LimitRecovery(chargePowerRaw, prevCluster?.MaxChargePowerKw, maxRecoveryKw, dt, usePrevious);
                double dischargePower = LimitRecovery(dischargePowerRaw, prevCluster?.MaxDischargePowerKw, maxRecoveryKw, dt, usePrevious);
                double chargeCurrent = LimitRecovery(chargeCurrentRaw, prevCluster?.MaxChargeCurrentA, maxRecoveryA, dt, usePrevious);
                double dischargeCurrent = LimitRecovery(dischargeCurrentRaw, prevCluster?.MaxDischargeCurrentA, maxRecoveryA, dt, usePrevious);

                var cl = new BmsClusterLimit
                {
                    MaxChargePowerKw = Math.Max(0, chargePower),
                    MaxDischargePowerKw = Math.Max(0, dischargePower),
                    MaxChargeCurrentA = Math.Max(0, chargeCurrent),
                    MaxDischargeCurrentA = Math.Max(0, dischargeCurrent),
                    ChargeReason = chargeReason,
                    DischargeReason = dischargeReason,
                    Soc = soc,
                    MaxCellOpenCircuitVoltage = maxOcv,
                    MinCellOpenCircuitVoltage = minOcv,
                    ChargeSocLatched = chargeSocLatched,
                    ChargeVoltageLatched = chargeVoltageLatched,
                    DischargeSocLatched = dischargeSocLatched,
                    DischargeVoltageLatched = dischargeVoltageLatched
                };
                clusterLimits.Add(cl);
                totalChargePowerKw += cl.MaxChargePowerKw;
                totalDischargePowerKw += cl.MaxDischargePowerKw;
                totalChargeCurrentA += cl.MaxChargeCurrentA;
                totalDischargeCurrentA += cl.MaxDischargeCurrentA;
                reasons.Add(chargeReason);
                reasons.Add(dischargeReason);
            }

            var envelope = new BmsPowerLimitEnvelope(
                Math.Max(0, totalChargePowerKw),
                Math.Max(0, totalDischargePowerKw),
                Math.Max(0, totalChargeCurrentA),
                Math.Max(0, totalDischargeCurrentA));
            var dominant = reasons.Count == 0 ? BmsLimitReason.Normal : reasons.Max();
            return new BmsLimitSnapshot
            {
                Envelope = envelope,
                Clusters = clusterLimits,
                Reason = dominant,
                FaultBlocked = false,
                PowerBasis = basis,
                Timestamp = state.Timestamp
            };
        }

        private static double LimitRecovery(double raw, double? previous, double maxRatePerSec, double dt, bool enabled)
        {
            if (!enabled || !previous.HasValue || !double.IsFinite(previous.Value))
                return raw;
            double prev = Math.Max(0, previous.Value);
            if (raw <= prev)
                return raw;
            if (maxRatePerSec <= 0 || !double.IsFinite(maxRatePerSec) || dt <= 0)
                return raw;
            return Math.Min(raw, prev + maxRatePerSec * dt);
        }

        private static BmsLimitReason ClassifyFactorReason(
            float factor,
            double soc,
            BmsCurrentLimitDeratingConfig cfg)
        {
            if (factor >= 0.9999f)
                return BmsLimitReason.Normal;
            // 仅用于快照的原因标注，不影响数值；按 SOC 是否处于降额段粗略判断。
            bool socDerate = soc >= cfg.ChargeSocFullBelow || soc <= cfg.DischargeSocFullAbove;
            if (!socDerate)
                return BmsLimitReason.Voltage;
            return BmsLimitReason.Soc;
        }

        private static BmsLimitReason ResolveReason(
            float socF,
            float tempF,
            float voltF,
            bool socLatched,
            bool voltageLatched)
        {
            if (socLatched)
                return BmsLimitReason.Soc;
            if (voltageLatched)
                return BmsLimitReason.Voltage;
            float min = Math.Min(socF, Math.Min(tempF, voltF));
            if (min >= 0.9999f)
                return BmsLimitReason.Normal;
            if (voltF <= socF && voltF <= tempF)
                return BmsLimitReason.Voltage;
            if (tempF <= socF)
                return BmsLimitReason.Temperature;
            return BmsLimitReason.Soc;
        }
    }
}
