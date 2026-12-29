using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using Xunit;
using System.Linq;

namespace EssSimulator.Tests.Bms;

public class BmsPredictiveSopTests
{
    public BmsPredictiveSopTests()
    {
        BmsCurrentLimitDerating.Active = new BmsCurrentLimitDeratingConfig();
    }

    private static BatteryRackSimulator CreateRack(double soc = 0.5, int clusters = 1, int packs = 2, int series = 10) =>
        BmsRackFactory.CreateRack(new BmsDeviceConfig
        {
            ClusterCount = clusters,
            PackCount = packs,
            CellSeriesCount = series,
            CellParallelCount = 1,
            CellNominalVoltage = 3.2,
            CellNominalCapacity = 314,
            CellInitialSoc = soc
        });

    private static BmsLimitConfig PredictiveConfig(
        double recoveryKw = 0,
        double recoveryA = 0,
        double socHysteresis = 0.005,
        double voltageHysteresis = 0.01) => new()
    {
        Mode = BmsLimitMode.PredictiveSop,
        PowerBasis = BmsPowerBasis.Dc,
        DefaultMaxRate = 0.5,
        MaxRecoveryKwPerSec = recoveryKw,
        MaxRecoveryAPerSec = recoveryA,
        SocHysteresis = socHysteresis,
        VoltageHysteresisV = voltageHysteresis
    };

    private static double BruteForceMaxCurrent(
        BatteryClusterSimulator cluster,
        double tableCurrent,
        bool charging)
    {
        double best = 0;
        const int steps = 20000;
        for (int i = 0; i <= steps; i++)
        {
            double current = tableCurrent * i / steps;
            var pred = cluster.PredictVoltage(charging ? current : -current);
            float factor = charging
                ? BmsCurrentLimitDerating.ChargeVoltageFactor((float)pred.MaxCellVoltage)
                : BmsCurrentLimitDerating.DischargeVoltageFactor((float)pred.MinCellVoltage);
            if (current <= tableCurrent * factor)
                best = current;
        }
        return best;
    }

    [Fact]
    public void ChargeSop_MatchesBruteForce_AndPowerUsesSamePredictedOperatingPoint()
    {
        var rack = CreateRack(soc: 0.82);
        rack.GetRackState()!.IsPcsLinked = true;
        var cfg = PredictiveConfig();

        var snapshot = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        var state = rack.GetRackState()!.ClusterStates![0];
        var cluster = rack._clusters[0];

        double baseCurrent = 314 * 0.5;
        double tableCurrent = baseCurrent * Math.Min(
            BmsCurrentLimitDerating.ChargeSocFactor((float)state.AvgPackSOC),
            BmsCurrentLimitDerating.ChargeTempFactor((float)state.MinPackTemp, (float)state.MaxPackTemp));
        double expectedI = BruteForceMaxCurrent(cluster, tableCurrent, charging: true);

        Assert.True(snapshot.Envelope.MaxChargeCurrentA > 1);
        Assert.Equal(expectedI, snapshot.Envelope.MaxChargeCurrentA, 0.05);

        var predAtLimit = cluster.PredictVoltage(snapshot.Envelope.MaxChargeCurrentA);
        Assert.Equal(
            snapshot.Envelope.MaxChargeCurrentA * predAtLimit.TotalVoltage / 1000.0,
            snapshot.Envelope.MaxChargePowerKw, 3);

        // 二分求解的约束点在 I = I_table × 电压因子 上（本例 SOC=0.82 电压降额生效）。
        float vf = BmsCurrentLimitDerating.ChargeVoltageFactor((float)predAtLimit.MaxCellVoltage);
        Assert.True(vf < 0.999f, $"期望电压降额生效，实际因子 {vf:F3}");
        Assert.Equal(tableCurrent * vf, snapshot.Envelope.MaxChargeCurrentA, 0.15);
        Assert.Equal(BmsLimitReason.Voltage, snapshot.Clusters[0].ChargeReason);
        Assert.False(snapshot.FaultBlocked);
    }

    [Fact]
    public void DischargeSop_MatchesBruteForce_AndUsesLowestPredictedCell()
    {
        var rack = CreateRack(soc: 0.19);
        rack.GetRackState()!.IsPcsLinked = true;
        var cfg = PredictiveConfig();
        // 0.5C 下该电芯模型尚未触及 3.10 V 放电降额起点；用 1C 让电压约束成为主导约束。
        cfg.DefaultMaxRate = 1.0;

        var snapshot = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        var state = rack.GetRackState()!.ClusterStates![0];
        var cluster = rack._clusters[0];

        double baseCurrent = 314 * 1.0;
        double tableCurrent = baseCurrent * Math.Min(
            BmsCurrentLimitDerating.DischargeSocFactor((float)state.AvgPackSOC),
            BmsCurrentLimitDerating.DischargeTempFactor((float)state.MinPackTemp, (float)state.MaxPackTemp));
        double expectedI = BruteForceMaxCurrent(cluster, tableCurrent, charging: false);

        Assert.True(snapshot.Envelope.MaxDischargeCurrentA > 1);
        Assert.Equal(expectedI, snapshot.Envelope.MaxDischargeCurrentA, 0.05);

        var predAtLimit = cluster.PredictVoltage(-snapshot.Envelope.MaxDischargeCurrentA);
        Assert.Equal(
            snapshot.Envelope.MaxDischargeCurrentA * predAtLimit.TotalVoltage / 1000.0,
            snapshot.Envelope.MaxDischargePowerKw, 3);
        float vf = BmsCurrentLimitDerating.DischargeVoltageFactor((float)predAtLimit.MinCellVoltage);
        Assert.True(vf < 0.999f, $"期望放电电压降额生效，实际因子 {vf:F3}");
        Assert.Equal(tableCurrent * vf, snapshot.Envelope.MaxDischargeCurrentA, 0.15);
    }

    [Fact]
    public void MultiCluster_SumsIndependentClusterLimits()
    {
        var singleRack = CreateRack(soc: 0.5);
        singleRack.GetRackState()!.IsPcsLinked = true;
        var single = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(singleRack, PredictiveConfig());

        var rack = CreateRack(soc: 0.5, clusters: 2);
        rack.GetRackState()!.IsPcsLinked = true;
        var two = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, PredictiveConfig());

        Assert.Equal(2, two.Clusters.Count);
        Assert.InRange(two.Envelope.MaxChargePowerKw,
            single.Envelope.MaxChargePowerKw * 1.94, single.Envelope.MaxChargePowerKw * 2.06);
        Assert.InRange(two.Envelope.MaxDischargePowerKw,
            single.Envelope.MaxDischargePowerKw * 1.94, single.Envelope.MaxDischargePowerKw * 2.06);
        Assert.Equal(two.Clusters.Sum(c => c.MaxChargeCurrentA), two.Envelope.MaxChargeCurrentA, 3);
    }

    [Fact]
    public void EquivalentMode_PredictsFromRepresentativeCell()
    {
        bool previousMode = BatteryCalcMode.CellPhysicsEnabled;
        try
        {
            BatteryCalcMode.CellPhysicsEnabled = false;
            var rack = CreateRack(soc: 0.5);
            rack.GetRackState()!.IsPcsLinked = true;
            rack.Update(0, 25, DateTime.UtcNow, TimeSpan.FromMilliseconds(100));
            var state = rack.GetRackState()!.ClusterStates![0];
            Assert.True(state.EquivalentCells);

            var pred = rack._clusters[0].PredictVoltage(157);
            double seriesCells = state.PackStates.Count * 10;
            Assert.Equal(pred.MaxCellVoltage * seriesCells, pred.TotalVoltage, 4);
            Assert.Equal(pred.MaxCellVoltage, pred.MinCellVoltage, 6);

            var snapshot = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, PredictiveConfig());
            Assert.True(snapshot.Envelope.MaxChargePowerKw > 0);
            Assert.True(snapshot.Envelope.MaxDischargePowerKw > 0);
        }
        finally
        {
            BatteryCalcMode.CellPhysicsEnabled = previousMode;
        }
    }

    [Fact]
    public void SocHysteresis_LatchesSocCutoff_AndRecoveryIsRateLimited()
    {
        var rack = CreateRack(soc: 0.92);
        rack.GetRackState()!.IsPcsLinked = true;
        var cfg = PredictiveConfig(recoveryKw: 5, recoveryA: 5, socHysteresis: 0.005);

        var s0 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        Assert.Equal(0, s0.Envelope.MaxChargePowerKw, 4);
        Assert.True(s0.Clusters[0].ChargeSocLatched);

        // 回落到 0.897（已在 0.90 以下但未超过 0.5% 回差）仍保持禁充锁存。
        rack.TrySetSoc(0.897, out _);
        var s1 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
            rack, cfg, previous: s0, elapsed: TimeSpan.FromSeconds(0.1));
        Assert.Equal(0, s1.Envelope.MaxChargePowerKw, 4);
        Assert.True(s1.Clusters[0].ChargeSocLatched);

        // 回落到 0.894 才解除锁存；从 0 恢复受 5 kW/s / 5 A/s 限制（100 ms 步长最多 0.5）。
        rack.TrySetSoc(0.894, out _);
        var s2 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
            rack, cfg, previous: s1, elapsed: TimeSpan.FromSeconds(0.1));
        Assert.False(s2.Clusters[0].ChargeSocLatched);
        Assert.True(s2.Envelope.MaxChargePowerKw > 0);
        Assert.True(s2.Envelope.MaxChargePowerKw <= 0.5 + 1e-6);
        Assert.True(s2.Envelope.MaxChargeCurrentA <= 0.5 + 1e-6);

        var s3 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
            rack, cfg, previous: s2, elapsed: TimeSpan.FromSeconds(0.1));
        Assert.True(s3.Envelope.MaxChargePowerKw > s2.Envelope.MaxChargePowerKw);
        Assert.True(s3.Envelope.MaxChargePowerKw <= s2.Envelope.MaxChargePowerKw + 0.5 + 1e-6);
        Assert.True(s3.Envelope.MaxChargeCurrentA <= s2.Envelope.MaxChargeCurrentA + 0.5 + 1e-6);

        // 降额方向立即生效：从低 SOC 高限值切到高 SOC 低限值，不按恢复速率慢慢降。
        rack.TrySetSoc(0.5, out _);
        var high = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        rack.TrySetSoc(0.86, out _);
        var drop = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
            rack, cfg, previous: high, elapsed: TimeSpan.FromSeconds(0.1));
        var dropFresh = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        Assert.Equal(dropFresh.Envelope.MaxChargePowerKw, drop.Envelope.MaxChargePowerKw, 4);
        Assert.True(drop.Envelope.MaxChargePowerKw < high.Envelope.MaxChargePowerKw);
    }

    [Fact]
    public void VoltageHysteresis_LatchesAndReleasesAfterMargin()
    {
        var previousDerating = BmsCurrentLimitDerating.Active;
        try
        {
            BmsCurrentLimitDerating.Active = new BmsCurrentLimitDeratingConfig
            {
                ChargeVoltageStartV = 3.10f,
                ChargeVoltageEndV = 3.25f,
                DischargeVoltageStartV = 3.10f,
                DischargeVoltageEndV = 2.80f
            };
            var rack = CreateRack(soc: 0.5);
            rack.GetRackState()!.IsPcsLinked = true;
            var cfg = PredictiveConfig(voltageHysteresis: 0.02);

            var s0 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
            Assert.Equal(0, s0.Envelope.MaxChargePowerKw, 4);
            Assert.True(s0.Clusters[0].ChargeVoltageLatched);

            // SOC=0.4 时 OCV≈3.24 V，仍高于解除阈值 3.25-0.02=3.23 V，保持锁存。
            rack.TrySetSoc(0.4, out _);
            var s1 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
                rack, cfg, previous: s0, elapsed: TimeSpan.FromSeconds(0.1));
            Assert.Equal(0, s1.Envelope.MaxChargePowerKw, 4);
            Assert.True(s1.Clusters[0].ChargeVoltageLatched);

            // SOC=0.3 时 OCV≈3.23 V，达到回差解除电压。
            rack.TrySetSoc(0.3, out _);
            var s2 = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(
                rack, cfg, previous: s1, elapsed: TimeSpan.FromSeconds(0.1));
            Assert.False(s2.Clusters[0].ChargeVoltageLatched);
            Assert.True(s2.Envelope.MaxChargePowerKw > 0);
        }
        finally
        {
            BmsCurrentLimitDerating.Active = previousDerating;
        }
    }

    [Fact]
    public void ProtectionAndUnlink_ReturnZeroSnapshotWithBlockFlag()
    {
        var rack = CreateRack(soc: 0.5);
        rack.GetRackState()!.IsPcsLinked = true;
        var cfg = PredictiveConfig();

        rack.GetRackState()!.IsFault = 1;
        var faulted = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        Assert.True(faulted.FaultBlocked);
        Assert.Equal(BmsPowerLimitEnvelope.Zero, faulted.Envelope);
        Assert.Equal(BmsLimitReason.Fault, faulted.Reason);

        rack.GetRackState()!.IsFault = 0;
        rack.GetRackState()!.IsPcsLinked = false;
        var unlinked = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, cfg);
        Assert.True(unlinked.FaultBlocked);
        Assert.Equal(BmsPowerLimitEnvelope.Zero, unlinked.Envelope);
        Assert.Equal(BmsLimitReason.Unlinked, unlinked.Reason);
        Assert.NotEmpty(unlinked.Clusters);
    }

    [Fact]
    public void LegacyModes_RemainSelectable_AndPredictiveRespectsValueBounds()
    {
        var rack = CreateRack(soc: 0.82);
        rack.GetRackState()!.IsPcsLinked = true;

        var equilibriumCfg = PredictiveConfig();
        equilibriumCfg.Mode = BmsLimitMode.EquilibriumOcv;
        var equilibrium = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, equilibriumCfg);

        var legacyCfg = PredictiveConfig();
        legacyCfg.Mode = BmsLimitMode.LegacyLoadVoltage;
        var legacy = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, legacyCfg);

        var predictiveCfg = PredictiveConfig();
        var predictive = BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(rack, predictiveCfg);

        Assert.True(equilibrium.Envelope.MaxChargePowerKw > 0);
        Assert.True(legacy.Envelope.MaxChargePowerKw > 0);
        Assert.True(predictive.Envelope.MaxChargePowerKw > 0);
        Assert.NotEqual(equilibrium.Envelope.MaxChargePowerKw, predictive.Envelope.MaxChargePowerKw, 2);
        Assert.False(predictive.FaultBlocked);
        Assert.True(predictive.Envelope.MaxChargePowerKw <=
            rack.GetRackConfig().ClusterConfig!.PackCount *
            rack.GetRackConfig().ClusterConfig!.PackConfig.SeriesCount *
            rack.GetRackConfig().ClusterConfig!.PackConfig.NominalVoltage *
            rack.GetRackConfig().ClusterConfig!.PackConfig.NominalCapacity / 1000.0 * 0.5 * 1.3);
    }
}
