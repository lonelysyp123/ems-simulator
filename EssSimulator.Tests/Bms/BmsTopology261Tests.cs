using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Bms;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssSimModelApi;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using EssSimulator.EssSimModelApi.Mappers;
using Xunit;

namespace EssSimulator.Tests.Bms;

/// <summary>
/// 260 串单柜（1 簇 × 5 Pack × 52S1P）BMS 拓扑适配：
/// 簇总压门限、初始镜像、单体统计都按实际串数，不再沿用 416 串。
/// </summary>
public class BmsTopology261Tests
{
    private static BmsDeviceConfig CabinetBms() => new()
    {
        Name = "BMS-01",
        ClusterCount = 1,
        PackCount = 5,
        CellSeriesCount = 52,
        CellParallelCount = 1,
        CellNominalVoltage = 3.2,
        CellNominalCapacity = 314,
        CellInitialSoc = 0.5,
        PackInternalResistance = 0.005,
        ClusterInternalResistance = 0.05,
        RackInternalResistance = 0.005
    };

    [Fact]
    public void ClusterThresholds_260Cells_UsesActualSeriesCount()
    {
        var thresholds = new ClusterThresholds(260);

        Assert.Equal(260 * 3.1f, thresholds.UndervoltageThreshold1!.Value, 2);
        Assert.Equal(260 * 2.9f, thresholds.UndervoltageThreshold2!.Value, 2);
        Assert.Equal(260 * 2.6f, thresholds.UndervoltageThreshold3!.Value, 2);
        Assert.Equal(260 * 3.4f, thresholds.OvervoltageThreshold1!.Value, 2);
        Assert.Equal(260 * 3.6f, thresholds.OvervoltageThreshold2!.Value, 2);
        Assert.Equal(260 * 3.9f, thresholds.OvervoltageThreshold3!.Value, 2);

        // 不传参时保持历史 416 串行为，避免影响其它工程/单测。
        var legacy = new ClusterThresholds();
        Assert.Equal(416 * 3.1f, legacy.UndervoltageThreshold1!.Value, 2);
    }

    [Fact]
    public void Generator_260Cells_UsesActualCountAndOcv()
    {
        var data = BmsDataGenerator.GenerateSampleData(
            1, 1, packCount: 5, cellsPerPack: 52, initialSoc: 0.5, CellModelDefaults.CreateLfp314Ah());

        var stack = data.BatteryStacks[0];
        var cluster = stack.Cluseter[0];

        Assert.Equal(845f, stack.TotalVoltage!.Value, 1);
        Assert.Equal(0.5f, stack.SOC!.Value, 3);
        Assert.Equal(260, cluster.ClusterCellVoltages.CellVoltages.Count);
        Assert.Equal(260, cluster.ClusterCellTemperatures.CellTemperatures.Count);
        Assert.All(cluster.ClusterCellVoltages.CellVoltages.Values,
            v => Assert.Equal(3.25f, v!.Value, 2));
    }

    [Fact]
    public void Mapper_260Cells_Clears416SamplesAndUsesActualCount()
    {
        var rack = BmsRackFactory.CreateRack(CabinetBms());
        var state = rack.GetRackState()!;
        state.IsPcsLinked = true;

        // 故意先造 416 串样本，验证映射前会清空残留。
        var data = BmsDataGenerator.GenerateSampleData(1, 1);

        int cellsPerCluster = BmsMapper.ResolveCellsPerCluster(rack);
        Assert.Equal(260, cellsPerCluster);

        BmsMapper.MapRackToStack(state, data, cellsPerCluster);
        BmsMapper.MapClusters(rack, data);

        var stack = data.BatteryStacks[0];
        var cluster = stack.Cluseter[0];

        Assert.Equal(260, cluster.ClusterCellVoltages.CellVoltages.Count);
        Assert.Equal(260, cluster.ClusterCellTemperatures.CellTemperatures.Count);
        Assert.Equal(3.25f, stack.AvgCellVoltage!.Value, 2);
        Assert.Equal(3.25f, cluster.Measurements.AvgCellVoltage!.Value, 2);
        Assert.Equal(845f, cluster.Measurements.CellVoltageSum!.Value, 1);
        Assert.Equal(3.25f, cluster.Measurements.MaxCellVoltage!.Value, 2);
        Assert.Equal(3.25f, cluster.Measurements.MinCellVoltage!.Value, 2);
    }

    [Fact]
    public void Protection_260Cells_NominalVoltageDoesNotTripClusterUndervoltage()
    {
        var rack = BmsRackFactory.CreateRack(CabinetBms());
        var cluster = rack.GetRackState()!.ClusterStates![0];
        cluster.TotalCurrent = -157;

        var alarms260 = new ClusterAlarms();
        BmsRackProtection.EvaluateCluster(cluster, 5, 52, new ClusterThresholds(260), alarms260, 1500f);

        Assert.False(alarms260.UndervoltageProtection);
        Assert.False(alarms260.UndervoltageAlarm);
        Assert.False(alarms260.UndervoltageFault);

        // 同一簇电压用 416 串门限会直接落到三级欠压，说明必须按实际串数初始化。
        var alarms416 = new ClusterAlarms();
        BmsRackProtection.EvaluateCluster(cluster, 5, 52, new ClusterThresholds(416), alarms416, 1500f);
        Assert.True(alarms416.UndervoltageFault);
    }
}
