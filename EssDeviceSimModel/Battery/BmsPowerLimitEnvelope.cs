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

    /// <summary>
    /// 从电池堆物理状态计算与 BMS DTO 相同口径的可执行功率包络。
    /// 约束按簇独立求值后求和，使用保守方向电芯电压/温度与平均 SOC；保护/未连接时返回零可执行包络。
    /// 电压降额与电流换算使用平衡开路电压（仅由 SOC 决定），不把充电/放电电流造成的瞬时极化
    /// 与内阻压降反馈进限值；否则外部周期重发设定值时，端电压↔限值会形成持续振荡。
    /// </summary>
    public static class BmsPowerLimitEnvelopeEvaluator
    {
        public const double DefaultMaxChargeRate = 0.5;

        public static BmsPowerLimitEnvelope Evaluate(
            BatteryRackSimulator rack,
            double maxChargeRate = DefaultMaxChargeRate)
        {
            ArgumentNullException.ThrowIfNull(rack);
            var state = rack.GetRackState();
            var clusterCfg = rack.GetRackConfig().ClusterConfig;
            if (state?.ClusterStates == null || clusterCfg == null
                || !state.IsPcsLinked || state.IsFault != 0
                || !double.IsFinite(maxChargeRate) || maxChargeRate <= 0)
            {
                return BmsPowerLimitEnvelope.Zero;
            }

            var pack = clusterCfg.PackConfig;
            double clusterEnergyKwh = clusterCfg.PackCount
                * pack.SeriesCount
                * pack.ParallelCount
                * pack.NominalVoltage
                * pack.NominalCapacity / 1000.0;
            double basePowerKw = Math.Max(0, clusterEnergyKwh) * maxChargeRate;
            if (basePowerKw <= 0)
                return BmsPowerLimitEnvelope.Zero;

            double chargePowerKw = 0, dischargePowerKw = 0;
            double chargeCurrentA = 0, dischargeCurrentA = 0;
            foreach (var cluster in state.ClusterStates)
            {
                if (cluster == null)
                    continue;

                float? maxCellV = null, minCellV = null, maxCellT = null, minCellT = null;
                if (cluster.EquivalentCells)
                {
                    float ocv = cluster.EquivalentCellOpenCircuitVoltage > 0
                        ? (float)cluster.EquivalentCellOpenCircuitVoltage
                        : (float)cluster.EquivalentCellVoltage;
                    maxCellV = minCellV = ocv;
                    maxCellT = minCellT = (float)cluster.EquivalentCellTemp;
                }
                else if (cluster.PackStates != null && cluster.PackStates.Count > 0)
                {
                    maxCellV = cluster.PackStates.Max(p => (float)(p.MaxCellOpenCircuitVoltage > 0
                        ? p.MaxCellOpenCircuitVoltage : p.MaxCellVoltage));
                    minCellV = cluster.PackStates.Min(p => (float)(p.MinCellOpenCircuitVoltage > 0
                        ? p.MinCellOpenCircuitVoltage : p.MinCellVoltage));
                    maxCellT = cluster.PackStates.Max(p => (float)p.MaxCellTemp);
                    minCellT = cluster.PackStates.Min(p => (float)p.MinCellTemp);
                }

                float chargeFactor = BmsCurrentLimitDerating.ChargeLimitFactor(
                    (float)cluster.AvgPackSOC, minCellT, maxCellT, maxCellV);
                float dischargeFactor = BmsCurrentLimitDerating.DischargeLimitFactor(
                    (float)cluster.AvgPackSOC, minCellT, maxCellT, minCellV);
                double c = basePowerKw * Math.Clamp(chargeFactor, 0f, 1f);
                double d = basePowerKw * Math.Clamp(dischargeFactor, 0f, 1f);
                chargePowerKw += c;
                dischargePowerKw += d;
                double voltageBasis = cluster.TotalOpenCircuitVoltage > 1
                    ? cluster.TotalOpenCircuitVoltage
                    : cluster.TotalVoltage;
                if (voltageBasis > 1)
                {
                    chargeCurrentA += c * 1000 / voltageBasis;
                    dischargeCurrentA += d * 1000 / voltageBasis;
                }
            }

            return new BmsPowerLimitEnvelope(
                Math.Max(0, chargePowerKw),
                Math.Max(0, dischargePowerKw),
                Math.Max(0, chargeCurrentA),
                Math.Max(0, dischargeCurrentA));
        }
    }
}
