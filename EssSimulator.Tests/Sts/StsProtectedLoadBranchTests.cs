using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Propagation;
using EssSimulator.EssDeviceSimModel.Solver;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsProtectedLoadBranchTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static RadialNetworkGraph CreateGraph()
    {
        var simCfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() }
        };
        var pcsCfg = new PcsPhysicalConfig();
        var pccCfg = new PccConfig();
        var network = NetworkTopologyBuilder.Build(
            simCfg, pcsCfg, new TransformerConfig(), new UnitTransformerConfig(),
            new LoadConfig(), pccCfg, pcsPerUnit: new[] { 2, 2 });
        return new RadialNetworkGraph(network, pccCfg, pcsCfg);
    }

    private static (double P, double Q) Collect(ElectricalBusNode bus)
    {
        bus.ResetPowerAggregation();
        bus.CollectFromContributors(new DeviceStepContext { Step = TimeSpan.FromSeconds(1) });
        return (bus.TotalActivePowerKw, bus.TotalReactivePowerKvar);
    }

    [Fact]
    public void Branch_LoadAppearsOnlyOnSelectedSource_AndMovesAfterTransfer()
    {
        var graph = CreateGraph();
        var busA = graph.UnitBuses690[0];
        var busB = graph.UnitBuses690[1];
        busA.LineVoltageV = 690;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 675;
        busB.FrequencyHz = 49.8;

        bool acceptB = false;
        var device = new StsDevice("sts1", new StsDeviceConfig
        {
            RatedCurrentA = 500,
            RatedConductionLossKw = 5
        });
        var branch = graph.AttachStsBranch(
            "sts1", device, RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            loadActivePowerKw: 300, loadReactivePowerKvar: 100,
            sourceAAcceptsLoad: () => true,
            sourceBAcceptsLoad: () => acceptB);

        graph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var onA = branch.GetSnapshot().Device;
        Assert.Equal(StsRunState.OnA, onA.RunState);
        var a = Collect(busA);
        var b = Collect(busB);
        Assert.Equal(-onA.InputActivePowerKw, a.P, 6);
        Assert.Equal(100, a.Q, 6);
        Assert.Equal(0, b.P);
        Assert.Equal(0, b.Q);

        // A 失电，B 有压有频但接载许可仍为 false：两个母线都不应出现该负载。
        busA.LineVoltageV = 0;
        busA.FrequencyHz = 0;
        graph.StepStsBranches(T0.AddSeconds(1), TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.Isolated, branch.GetSnapshot().Device.RunState);
        Assert.Equal(0, Collect(busA).P);
        Assert.Equal(0, Collect(busB).P);

        acceptB = true;
        graph.StepStsBranches(T0.AddSeconds(2), TimeSpan.FromSeconds(1));
        graph.StepStsBranches(T0.AddSeconds(3), TimeSpan.FromSeconds(1));
        var onB = branch.GetSnapshot().Device;
        Assert.Equal(StsRunState.OnB, onB.RunState);
        Assert.Equal(0, Collect(busA).P);
        var bAfter = Collect(busB);
        Assert.Equal(-onB.InputActivePowerKw, bAfter.P, 6);
        Assert.Equal(100, bAfter.Q, 6);
        Assert.True(onB.LossKw > 0);
    }

    [Fact]
    public void Attach_RejectsMismatchedVoltage_UnknownOrSameBus_AndDuplicateBranch()
    {
        var graph = CreateGraph();
        var wrong = new StsDevice("wrong", new StsDeviceConfig
        {
            VoltageProfileId = StsVoltageProfileCatalog.Lv380Id
        });
        Assert.Throws<ArgumentException>(() => graph.AttachStsBranch(
            "wrong", wrong, RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            100, 0, () => true, () => true));
        Assert.Throws<ArgumentException>(() => graph.AttachStsBranch(
            "same", new StsDevice("sts", new StsDeviceConfig()),
            RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(0),
            100, 0, () => true, () => true));
        Assert.Throws<ArgumentException>(() => graph.AttachStsBranch(
            "missing", new StsDevice("sts", new StsDeviceConfig()),
            "BUS_NOT_FOUND", RuntimeBusIds.Unit690(1),
            100, 0, () => true, () => true));
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.AttachStsBranch(
            "negative", new StsDevice("sts", new StsDeviceConfig()),
            RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            -100, 0, () => true, () => true));

        graph.AttachStsBranch(
            "sts1", new StsDevice("sts1", new StsDeviceConfig()),
            RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            100, 0, () => true, () => true);
        Assert.Throws<ArgumentException>(() => graph.AttachStsBranch(
            "STS1", new StsDevice("sts2", new StsDeviceConfig()),
            RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            100, 0, () => true, () => true));
    }

    [Fact]
    public void SweepEngine_StepsAttachedBranchBeforePowerCollection()
    {
        var simCfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() }
        };
        using var ess = new EnergyStorageSystem(
            simCfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        var device = new StsDevice("sts_runtime", new StsDeviceConfig
        {
            PreferredSource = StsSourceId.B
        });
        var branch = ess.RadialGraph.AttachStsBranch(
            "sts_runtime", device,
            RuntimeBusIds.Unit690(0), RuntimeBusIds.Unit690(1),
            300, 100,
            sourceAAcceptsLoad: () => true,
            sourceBAcceptsLoad: () => true);

        for (int i = 0; i < 4; i++)
        {
            ess.PowerSweepEngine.SolveCycle(
                T0.AddSeconds(i), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        var snapshot = branch.GetSnapshot();
        Assert.Equal(StsRunState.OnB, snapshot.Device.RunState);
        Assert.True(snapshot.Device.IsOutputEnergized);
        Assert.True(snapshot.Device.OutputActivePowerKw > 0);

        var busB = ess.RadialGraph.UnitBuses690[1];
        var contribution = busB.Contributors
            .Single(c => c.ContributorId == "sts_runtime:sourceB")
            .GetBusPowerContribution(new DeviceStepContext());
        Assert.Equal(-snapshot.Device.InputActivePowerKw, contribution.ActivePowerKw, 6);
        Assert.Equal(100, contribution.ReactivePowerKvar, 6);
    }
}
