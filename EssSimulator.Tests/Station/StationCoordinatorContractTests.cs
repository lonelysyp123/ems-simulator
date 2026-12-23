using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Propagation;
using EssSimulator.EssDeviceSimModel.Station;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Station;

public class StationCoordinatorContractTests
{
    private sealed class RecordingCoordinator : IStationCoordinator
    {
        private readonly Dictionary<string, Func<bool>> _bAcceptance =
            new(StringComparer.OrdinalIgnoreCase);
        public List<string> AttachedBranchIds { get; } = new();
        public List<string> RegisterCalls { get; } = new();
        public int StepCount { get; private set; }
        public DateTime LastStepTime { get; private set; }

        public void OnStsBranchAttached(StsProtectedLoadBranch branch)
        {
            AttachedBranchIds.Add(branch.BranchId);
            _bAcceptance[branch.BranchId] = () => true;
        }

        public bool IsStsSourceBAccepted(string branchId) =>
            _bAcceptance.TryGetValue(branchId, out var gate) && gate();

        public void RegisterStsSourceBAcceptance(string branchId, Func<bool>? acceptance)
        {
            RegisterCalls.Add(branchId);
            if (acceptance == null)
                _bAcceptance.Remove(branchId);
            else
                _bAcceptance[branchId] = acceptance;
        }

        public void Step(DateTime simulationTime, TimeSpan elapsed)
        {
            StepCount++;
            LastStepTime = simulationTime;
        }
    }

    private static SimulatorConfig CreateConfig()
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
                    ProtectedLoadActivePowerKw = 100,
                    Device = new StsDeviceConfig
                    {
                        VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
                        RatedCurrentA = 500,
                        RatedConductionLossKw = 5
                    }
                }
            }
        };
    }

    private static EnergyStorageSystem CreateEss(out RecordingCoordinator fake)
    {
        var captured = new RecordingCoordinator();
        fake = captured;
        return new EnergyStorageSystem(
            CreateConfig(),
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig(),
            stationCoordinatorFactory: _ => captured);
    }

    [Fact]
    public void CustomCoordinator_IsInjectedBeforeStsInitialization_AndReceivesLifecycleCalls()
    {
        using var ess = CreateEss(out var fake);

        Assert.Same(fake, ess.StationCoordinator);
        Assert.Equal(new[] { "sts1" }, fake.AttachedBranchIds);
        Assert.True(fake.IsStsSourceBAccepted("sts1"));

        // 可替换协调器在 PlantEngine 的每步只被调用一次，证明通用主循环不再直接依赖柴油机实现。
        var t0 = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        ess.PlantEngine.Step(t0, TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.1));
        Assert.Equal(1, fake.StepCount);
        Assert.Equal(t0, fake.LastStepTime);

        ess.RegisterStsSourceBAcceptance("sts1", () => false);
        Assert.Equal(new[] { "sts1" }, fake.RegisterCalls);
        Assert.False(fake.IsStsSourceBAccepted("sts1"));
    }

    [Fact]
    public void DefaultCoordinator_IsLegacyDieselStsImplementation_AndCanBeReplacedByFactory()
    {
        using var ess = new EnergyStorageSystem(
            new SimulatorConfig { Devices = { new EssUnitConfig() } },
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());

        Assert.IsType<DieselStsStationCoordinator>(ess.StationCoordinator);
        Assert.Empty(ess.StsBranches);
    }
}
