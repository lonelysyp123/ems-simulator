using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsRuntimeIntegrationTests
{
    private static SimulatorConfig ConfigWithSts()
    {
        return new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Unit690(0),
                    SourceBBusId = RuntimeBusIds.Unit690(1),
                    ProtectedLoadActivePowerKw = 300,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "1# STS",
                        RatedCurrentA = 500,
                        RatedConductionLossKw = 5
                    }
                }
            }
        };
    }

    private static EnergyStorageSystem CreateEss(SimulatorConfig cfg) =>
        new(cfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());

    [Fact]
    public void ConfiguredBranch_IsAttached_AndBRequiresRuntimeAcceptance()
    {
        using var ess = CreateEss(ConfigWithSts());
        var branch = Assert.Single(ess.StsBranches);
        Assert.Equal("sts1", branch.BranchId);
        Assert.Equal(RuntimeBusIds.Unit690(0), branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Unit690(1), branch.SourceBBusId);
        Assert.Equal(300, branch.ProtectedLoadActivePowerKw);
        Assert.True(ess.TryGetStsBranch("STS1", out var byId));
        Assert.Same(branch, byId);
        Assert.False(ess.TryGetStsBranch("missing", out _));

        var busA = ess.RadialGraph.UnitBuses690[0];
        var busB = ess.RadialGraph.UnitBuses690[1];
        busA.LineVoltageV = 690;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 675;
        busB.FrequencyHz = 49.8;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.OnA, branch.GetSnapshot().Device.RunState);

        // 没有注册 B 区许可时，即使 B 有压有频也不能接负载。
        busA.LineVoltageV = 0;
        busA.FrequencyHz = 0;
        ess.RadialGraph.StepStsBranches(now.AddSeconds(1), TimeSpan.FromSeconds(1));
        ess.RadialGraph.StepStsBranches(now.AddSeconds(2), TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.Isolated, branch.GetSnapshot().Device.RunState);
        Assert.Equal(StsSourceId.B, branch.GetSnapshot().Device.PendingSource);
        Assert.Equal(0, branch.GetSnapshot().Allocation.SourceB.ActivePowerKw);

        bool allowB = false;
        ess.RegisterStsSourceBAcceptance("sts1", () => allowB);
        ess.RadialGraph.StepStsBranches(now.AddSeconds(3), TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.Isolated, branch.GetSnapshot().Device.RunState);

        allowB = true;
        ess.RadialGraph.StepStsBranches(now.AddSeconds(4), TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.OnB, branch.GetSnapshot().Device.RunState);
        Assert.Equal(300, branch.GetSnapshot().Allocation.Output.ActivePowerKw);

        ess.RegisterStsSourceBAcceptance("sts1", null);
        Assert.Throws<ArgumentException>(() => ess.RegisterStsSourceBAcceptance("missing", () => true));
    }

    [Fact]
    public void InvalidConfiguredBranch_IsRejectedDuringInitialization()
    {
        var cfg = ConfigWithSts();
        cfg.StsBranches[0].SourceBBusId = "BUS_NOT_FOUND";
        Assert.Throws<ArgumentException>(() => CreateEss(cfg));

        var duplicate = ConfigWithSts();
        duplicate.StsBranches.Add(new StsBranchRuntimeConfig
        {
            Id = "STS1",
            SourceABusId = RuntimeBusIds.Unit690(0),
            SourceBBusId = RuntimeBusIds.Unit690(1),
            Device = new StsDeviceConfig()
        });
        Assert.Throws<ArgumentException>(() => CreateEss(duplicate));
    }

    [Fact]
    public void NoStsConfig_LeavesBranchListEmpty()
    {
        using var ess = CreateEss(new SimulatorConfig());
        Assert.Empty(ess.StsBranches);
        Assert.False(ess.TryGetStsBranch("anything", out _));
    }
}
