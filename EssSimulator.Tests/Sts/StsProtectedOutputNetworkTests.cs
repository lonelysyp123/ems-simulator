using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Pv;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsProtectedOutputNetworkTests
{
    private static SimulatorConfig ConfigWithNetwork(
        double loadKw = 600,
        double? storageSoc = null,
        bool gridForming = true,
        bool autoBalance = false,
        bool allowReverse = true,
        params StsOutputPvConfig[] pvs)
    {
        var network = new StsProtectedOutputNetworkConfig
        {
            BusId = "protected-bus",
            Name = "关键负荷保护母线",
            AutoBalanceStorageInGridMode = autoBalance,
            AllowReversePower = allowReverse,
            Loads =
            {
                new StsOutputLoadConfig
                {
                    Id = "load1", Name = "关键负载", ActivePowerKw = loadKw, ReactivePowerKvar = 100
                }
            }
        };
        network.PvUnits.AddRange(pvs);
        if (storageSoc != null)
        {
            network.Storages.Add(new StsOutputStorageConfig
            {
                Id = "storage1",
                Name = "保护母线构网储能",
                RatedPowerKw = 1000,
                MaxPowerKw = 1000,
                MaxChargePowerKw = 1000,
                MaxDischargePowerKw = 1000,
                RatedEnergyKwh = 1000,
                InitialSoc = storageSoc.Value,
                MinSoc = 0.1,
                MaxSoc = 0.95,
                Efficiency = 1.0,
                MaxChargeRate = 2.0,
                GridFormingEnabled = gridForming
            });
        }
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
                    ProtectedLoadActivePowerKw = loadKw,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "关键负荷 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
                        RatedCurrentA = 2000,
                        RatedConductionLossKw = 0
                    },
                    OutputNetwork = network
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

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GridLoss_DownstreamStorageFormsVoltageAndServesLoadUntilSocLimit()
    {
        using var ess = CreateEss(ConfigWithNetwork(storageSoc: 0.6));
        var busA = ess.RadialGraph.UnitBuses690[0];
        var busB = ess.RadialGraph.UnitBuses690[1];
        busA.LineVoltageV = 690;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 0;
        busB.FrequencyHz = 0;
        var branch = Assert.Single(ess.StsBranches);

        // 外部 A 输入合格：由 A 带载；此配置储能不参与并网平衡，不外送。
        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var grid = branch.GetSnapshot();
        Assert.Equal(StsRunState.OnA, grid.Device.RunState);
        Assert.Equal(600, grid.ProtectedOutput!.NetExchangeActivePowerKw, 3);
        Assert.False(grid.ProtectedOutput.LocalGridFormingActive);
        Assert.Equal(0.6, grid.ProtectedOutput.WeightedSoc, 6);

        // 电网失电：STS 断开，输出侧构网 PCS 建压，600 kW 全部由本地储能承担。
        busA.LineVoltageV = 0;
        busA.FrequencyHz = 0;
        ess.RadialGraph.StepStsBranches(T0.AddSeconds(1), TimeSpan.FromSeconds(1));
        var island = branch.GetSnapshot();
        Assert.Equal(StsSourceId.None, island.Device.ActiveSource);
        var output = island.ProtectedOutput!;
        Assert.True(output.OutputBusEnergized);
        Assert.True(output.LocalGridFormingActive);
        Assert.Equal("LocalGridForming", output.SupplyMode);
        Assert.Equal(690, output.LineVoltageV);
        Assert.Equal(50, output.FrequencyHz);
        Assert.Equal(600, output.ServedLoadActivePowerKw, 3);
        Assert.Equal(0, output.UnservedLoadActivePowerKw, 3);
        Assert.Equal(600, output.StorageDischargePowerKw, 3);
        Assert.Equal(0, output.NetExchangeActivePowerKw, 3);
        Assert.Equal(0, island.Allocation.SourceA.ActivePowerKw, 3);
        Assert.Equal(0, island.Allocation.SourceB.ActivePowerKw, 3);
        Assert.Equal(0, island.Allocation.UnservedActivePowerKw, 3);
        Assert.True(output.Storages[0].GridFormingActive);
        Assert.Equal(0.6 - 600.0 / 1000.0 / 3600.0, output.WeightedSoc, 8);

        // 储能可用功率/SOC不足时只供可承担部分，其余明确计未供电，不伪造平衡。
        using var low = CreateEss(ConfigWithNetwork(loadKw: 600, storageSoc: 0.101));
        var lowBranch = Assert.Single(low.StsBranches);
        low.RadialGraph.StepStsBranches(T0, TimeSpan.FromMinutes(1));
        var lowOut = lowBranch.GetSnapshot().ProtectedOutput!;
        Assert.True(lowOut.OutputBusEnergized);
        Assert.True(lowOut.ServedLoadActivePowerKw > 0);
        Assert.True(lowOut.ServedLoadActivePowerKw < 600);
        Assert.Equal(600 - lowOut.ServedLoadActivePowerKw, lowOut.UnservedLoadActivePowerKw, 3);
        Assert.Equal(lowOut.UnservedLoadActivePowerKw, lowBranch.GetSnapshot().Allocation.UnservedActivePowerKw, 3);
    }

    [Fact]
    public void NoGridFormingStorage_OutputDeEnergizesAndUnservedLoadDoesNotUseDeadInputs()
    {
        using var ess = CreateEss(ConfigWithNetwork(gridForming: false, storageSoc: 0.8));
        var branch = Assert.Single(ess.StsBranches);
        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var output = branch.GetSnapshot().ProtectedOutput!;
        Assert.False(output.OutputBusEnergized);
        Assert.False(output.LocalGridFormingActive);
        Assert.Equal("DeEnergized", output.SupplyMode);
        Assert.Equal(0, output.ServedLoadActivePowerKw);
        Assert.Equal(600, output.UnservedLoadActivePowerKw);
        Assert.Equal(0, output.StorageDischargePowerKw);
        Assert.Equal(0.8, output.WeightedSoc, 6);
    }

    [Fact]
    public void ProtectedBus_PvAndStorageAndLoad_BalanceTogetherInGridAndIslandModes()
    {
        var pv = new StsOutputPvConfig
        {
            Id = "pv1",
            Name = "保护母线光伏",
            Unit = new PvUnitRuntimeConfig
            {
                Name = "保护母线光伏",
                InverterCount = 1,
                StringCount = 16,
                ModulesPerString = 30,
                InverterRatedPowerKw = 320,
                InverterMaxPowerKw = 320,
                InverterRatedReactivePowerKvar = 0
            }
        };
        using var ess = CreateEss(ConfigWithNetwork(
            loadKw: 500, storageSoc: 0.5, autoBalance: true, allowReverse: true, pvs: pv));
        var branch = Assert.Single(ess.StsBranches);
        var device = Assert.Single(branch.OutputNetwork!.PvDevices);
        device.SetPlaneIrradianceWm2(200);
        device.ArrayA.SetAmbientTemperatureC(25);
        device.ArrayB.SetAmbientTemperatureC(25);

        var busA = ess.RadialGraph.UnitBuses690[0];
        var busB = ess.RadialGraph.UnitBuses690[1];
        busA.LineVoltageV = 690;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 0;
        busB.FrequencyHz = 0;
        var now = T0;
        for (int i = 0; i < 3; i++)
        {
            now = now.AddSeconds(1);
            ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        }
        var grid = branch.GetSnapshot().ProtectedOutput!;
        Assert.Equal("AConnected", grid.SupplyMode);
        Assert.True(grid.PvAvailableActivePowerKw > 0);
        Assert.Equal(grid.PvAvailableActivePowerKw, grid.PvUsedActivePowerKw, 3);
        // 并网时 PV 先供本地负载，缺额由储能补足；反转策略关闭前净交换可为 0。
        Assert.Equal(500, grid.ServedLoadActivePowerKw, 3);
        Assert.Equal(Math.Max(0, 500 - grid.PvAvailableActivePowerKw), grid.StorageDischargePowerKw, 2);
        Assert.Equal(0, grid.NetExchangeActivePowerKw, 2);
        double socBeforeOutage = grid.WeightedSoc;
        Assert.True(socBeforeOutage < 0.5);

        busA.LineVoltageV = 0;
        busA.FrequencyHz = 0;
        ess.RadialGraph.StepStsBranches(now.AddSeconds(1), TimeSpan.FromSeconds(1));
        var island = branch.GetSnapshot().ProtectedOutput!;
        Assert.Equal("LocalGridForming", island.SupplyMode);
        Assert.True(island.PvUsedActivePowerKw > 0);
        Assert.Equal(island.PvUsedActivePowerKw + island.StorageDischargePowerKw - island.StorageChargePowerKw,
            island.ServedLoadActivePowerKw, 3);
        Assert.Equal(500, island.ServedLoadActivePowerKw, 3);
        Assert.Equal(0, island.NetExchangeActivePowerKw, 3);
        Assert.True(island.WeightedSoc < socBeforeOutage);
    }

    [Fact]
    public void IslandPvSurplus_ChargesStorageOrCurtailsWithoutExportingThroughOpenSts()
    {
        var pv = new StsOutputPvConfig
        {
            Id = "pv1", Name = "保护母线光伏",
            Unit = new PvUnitRuntimeConfig
            {
                Name = "保护母线光伏", InverterCount = 1, StringCount = 16, ModulesPerString = 30,
                InverterRatedPowerKw = 320, InverterMaxPowerKw = 320, InverterRatedReactivePowerKvar = 0
            }
        };
        using var ess = CreateEss(ConfigWithNetwork(
            loadKw: 20, storageSoc: 0.5, autoBalance: true, allowReverse: true, pvs: pv));
        var branch = Assert.Single(ess.StsBranches);
        var device = Assert.Single(branch.OutputNetwork!.PvDevices);
        device.SetPlaneIrradianceWm2(800);
        device.ArrayA.SetAmbientTemperatureC(25);
        device.ArrayB.SetAmbientTemperatureC(25);

        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var output = branch.GetSnapshot().ProtectedOutput!;
        Assert.Equal("LocalGridForming", output.SupplyMode);
        Assert.True(output.PvAvailableActivePowerKw > 20);
        Assert.Equal(20, output.ServedLoadActivePowerKw, 3);
        Assert.Equal(output.PvAvailableActivePowerKw - 20, output.StorageChargePowerKw, 2);
        Assert.Equal(0, output.StorageDischargePowerKw, 3);
        Assert.Equal(output.PvAvailableActivePowerKw, output.PvUsedActivePowerKw, 3);
        Assert.Equal(0, output.NetExchangeActivePowerKw, 3);
        Assert.True(output.WeightedSoc > 0.5);
    }

    [Fact]
    public void ProtectedOutputBranch_AcceptsEitherABSourceZoneWithoutFixedSourceType_AndAutoReconnects()
    {
        using var ess = CreateEss(ConfigWithNetwork(loadKw: 200, storageSoc: 0.6, autoBalance: false));
        var busA = ess.RadialGraph.UnitBuses690[0];
        var busB = ess.RadialGraph.UnitBuses690[1];
        busA.LineVoltageV = 0; busA.FrequencyHz = 0;
        busB.LineVoltageV = 690; busB.FrequencyHz = 50;
        var branch = Assert.Single(ess.StsBranches);
        var now = T0;
        ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        var onB = branch.GetSnapshot();
        Assert.Equal(StsRunState.OnB, onB.Device.RunState);
        Assert.Equal(200, onB.ProtectedOutput!.NetExchangeActivePowerKw, 3);
        Assert.Equal("BConnected", onB.ProtectedOutput.SupplyMode);

        // B 输入也失电：本地构网支撑输出母线。
        busB.LineVoltageV = 0; busB.FrequencyHz = 0;
        now = now.AddSeconds(1);
        ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        Assert.True(branch.GetSnapshot().ProtectedOutput!.LocalGridFormingActive);
        Assert.Equal("LocalGridForming", branch.GetSnapshot().ProtectedOutput!.SupplyMode);

        // A 电源恢复：本地先继续供电，合格/开路时间满足后自动回并到 A，再恢复外部供电。
        busA.LineVoltageV = 690; busA.FrequencyHz = 50;
        now = now.AddSeconds(1);
        ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        Assert.Equal(StsRunState.OnA, branch.GetSnapshot().Device.RunState);
        now = now.AddSeconds(1);
        ess.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
        var restored = branch.GetSnapshot();
        Assert.Equal(StsRunState.OnA, restored.Device.RunState);
        Assert.Equal("AConnected", restored.ProtectedOutput!.SupplyMode);
        Assert.False(restored.ProtectedOutput.LocalGridFormingActive);
        Assert.Equal(200, restored.ProtectedOutput.NetExchangeActivePowerKw, 3);
        Assert.Equal(0, restored.ProtectedOutput.StorageDischargePowerKw, 3);
    }

    [Fact]
    public void GridConnectedPvSurplus_ExportsWhenReverseAllowed_OtherwiseCurtailsToZeroExchange()
    {
        static StsOutputPvConfig MakePv() => new()
        {
            Id = "pv1", Name = "保护母线光伏",
            Unit = new PvUnitRuntimeConfig
            {
                Name = "保护母线光伏", InverterCount = 1, StringCount = 16, ModulesPerString = 30,
                InverterRatedPowerKw = 320, InverterMaxPowerKw = 320, InverterRatedReactivePowerKvar = 0
            }
        };
        static EnergyStorageSystem MakeEss(bool reverse)
        {
            var ess = CreateEss(ConfigWithNetwork(
                loadKw: 20, storageSoc: null, autoBalance: true, allowReverse: reverse, pvs: MakePv()));
            var pvDevice = Assert.Single(ess.StsBranches[0].OutputNetwork!.PvDevices);
            pvDevice.SetPlaneIrradianceWm2(800);
            pvDevice.ArrayA.SetAmbientTemperatureC(25);
            pvDevice.ArrayB.SetAmbientTemperatureC(25);
            var a = ess.RadialGraph.UnitBuses690[0];
            a.LineVoltageV = 690; a.FrequencyHz = 50;
            return ess;
        }
        using (var exportEss = MakeEss(true))
        {
            var now = T0;
            for (int i = 0; i < 3; i++)
            {
                now = now.AddSeconds(1);
                exportEss.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
            }
            var branch = exportEss.StsBranches[0];
            var output = branch.GetSnapshot().ProtectedOutput!;
            Assert.True(output.PvAvailableActivePowerKw > 20);
            Assert.True(output.NetExchangeActivePowerKw < 0, "PV surplus must export as negative input demand");
            Assert.Equal(output.PvAvailableActivePowerKw, output.PvUsedActivePowerKw, 3);
            Assert.Equal(0, output.PvCurtailedActivePowerKw, 3);
            Assert.True(branch.GetSnapshot().Allocation.SourceA.ActivePowerKw < 0);
        }
        using (var noExportEss = MakeEss(false))
        {
            var now = T0;
            for (int i = 0; i < 3; i++)
            {
                now = now.AddSeconds(1);
                noExportEss.RadialGraph.StepStsBranches(now, TimeSpan.FromSeconds(1));
            }
            var output = noExportEss.StsBranches[0].GetSnapshot().ProtectedOutput!;
            Assert.True(output.PvAvailableActivePowerKw > 20);
            Assert.Equal(0, output.NetExchangeActivePowerKw, 3);
            Assert.Equal(20, output.PvUsedActivePowerKw, 3);
            Assert.Equal(output.PvAvailableActivePowerKw - 20, output.PvCurtailedActivePowerKw, 3);
        }
    }

    [Fact]
    public void OutputNetworkBranch_WithDieselConfigured_DoesNotLockBZoneToDieselOnly()
    {
        var cfg = new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() },
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "未运行的柴发",
                EnableIslandMode = true,
                RatedPowerKw = 1000
            },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Station35Mains,
                    SourceBBusId = RuntimeBusIds.Station35,
                    ProtectedLoadActivePowerKw = 50,
                    ProtectedLoadReactivePowerKvar = 10,
                    Device = new StsDeviceConfig
                    {
                        Name = "35kV 受保护网络 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
                        RatedCurrentA = 1000,
                        RatedConductionLossKw = 0
                    },
                    OutputNetwork = new StsProtectedOutputNetworkConfig
                    {
                        BusId = "bus-protected",
                        Name = "保护母线",
                        AutoBalanceStorageInGridMode = false,
                        Loads = { new StsOutputLoadConfig { Id = "l1", ActivePowerKw = 50, ReactivePowerKvar = 10 } }
                    }
                }
            }
        };
        using var ess = CreateEss(cfg);
        var branch = Assert.Single(ess.StsBranches);
        ess.RadialGraph.Bus35Mains.LineVoltageV = 0;
        ess.RadialGraph.Bus35Mains.FrequencyHz = 0;
        // B 侧由电网或其它实际电源建压；柴发对象存在但处于 Stopped，不得固定封锁 B。
        ess.RadialGraph.Bus35.LineVoltageV = 35000;
        ess.RadialGraph.Bus35.FrequencyHz = 50;
        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var snap = branch.GetSnapshot();
        Assert.Equal(DieselGeneratorRunState.Stopped, ess.DieselGenerator!.GetSnapshot().RunState);
        Assert.Equal(StsRunState.OnB, snap.Device.RunState);
        Assert.Equal(StsSourceId.B, snap.Device.ActiveSource);
        Assert.Equal("BConnected", snap.ProtectedOutput!.SupplyMode);
        Assert.Equal(50, snap.ProtectedOutput.NetExchangeActivePowerKw, 3);
    }

    [Fact]
    public void PredictGridExchangeForCapacity_UsesDownstreamStorageDispatchNotStaticLoadScalar()
    {
        using var balancing = CreateEss(ConfigWithNetwork(
            loadKw: 600, storageSoc: 0.6, autoBalance: true));
        var branch = Assert.Single(balancing.StsBranches);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw);
        var predicted = branch.PredictGridExchangeForCapacity();
        Assert.NotNull(predicted);
        Assert.Equal(0, predicted!.NetExchangeActivePowerKw, 3);
        Assert.Equal(600, predicted.StorageDischargePowerKw, 3);
        Assert.Equal(0.6, branch.OutputNetwork!.LastSnapshot.WeightedSoc, 8);

        using var noBalance = CreateEss(ConfigWithNetwork(
            loadKw: 600, storageSoc: 0.6, autoBalance: false));
        var predictedNoBalance = noBalance.StsBranches[0].PredictGridExchangeForCapacity()!;
        Assert.Equal(600, predictedNoBalance.NetExchangeActivePowerKw, 3);
        Assert.Equal(0, predictedNoBalance.StorageDischargePowerKw, 3);
    }

    private static SimulatorConfig ConfigWithTransformerBranch(
        bool withGridFormingStorage, StsOutputPvConfig? pvOnSecondary = null)
    {
        var transformer = new StsOutputTransformerConfig
        {
            Id = "stepdown-xf",
            Name = "2级变压器",
            PrimaryBusId = "protected-bus",
            SecondaryBusId = "protected-bus-690",
            SecondaryBusName = "保护690母线",
            PrimaryVoltageV = 35000,
            SecondaryVoltageV = 690,
            RatedPowerKva = 1000,
            NoLoadLossKw = 0.1,
            LoadLossKw = 1.0,
            ImpedancePercent = 5,
            Loads =
            {
                new StsOutputLoadConfig
                {
                    Id = "load690", Name = "690V负载", ActivePowerKw = 600, ReactivePowerKvar = 100
                }
            }
        };
        if (withGridFormingStorage)
        {
            transformer.Storages.Add(new StsOutputStorageConfig
            {
                Id = "storage690",
                Name = "690V构网储能",
                RatedPowerKw = 1000,
                MaxPowerKw = 1000,
                MaxChargePowerKw = 1000,
                MaxDischargePowerKw = 1000,
                RatedEnergyKwh = 1000,
                InitialSoc = 0.6,
                MinSoc = 0.1,
                MaxSoc = 0.95,
                Efficiency = 1.0,
                MaxChargeRate = 2.0,
                GridFormingEnabled = true
            });
        }
        if (pvOnSecondary != null)
            transformer.PvUnits.Add(pvOnSecondary);
        return new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Station35Mains,
                    SourceBBusId = RuntimeBusIds.Station35,
                    ProtectedLoadActivePowerKw = 600,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "关键负荷 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
                        RatedCurrentA = 2000
                    },
                    OutputNetwork = new StsProtectedOutputNetworkConfig
                    {
                        BusId = "protected-bus",
                        Name = "关键负荷保护母线",
                        Transformers = { transformer }
                    }
                }
            }
        };
    }

    [Fact]
    public void TransformerBranch_SecondaryLoadAndLossesParticipateInExternalExchange()
    {
        using var ess = CreateEss(ConfigWithTransformerBranch(withGridFormingStorage: false));
        var busA = ess.RadialGraph.Bus35Mains;
        var busB = ess.RadialGraph.Bus35;
        busA.LineVoltageV = 35000;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 0;
        busB.FrequencyHz = 0;
        var branch = Assert.Single(ess.StsBranches);
        Assert.Equal(600, branch.ProtectedLoadActivePowerKw, 3);

        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var output = branch.GetSnapshot().ProtectedOutput!;
        var transformer = Assert.Single(output.Transformers);
        Assert.Equal("stepdown-xf", transformer.Id);
        Assert.True(transformer.SecondaryBusEnergized);
        Assert.Equal(690, transformer.SecondaryLineVoltageV, 3);
        Assert.Equal(600, transformer.SecondaryActivePowerKw, 3);
        Assert.True(transformer.LossActivePowerKw > 0.3 && transformer.LossActivePowerKw < 0.8);
        Assert.True(transformer.LossReactivePowerKvar > 10);
        Assert.Equal(transformer.SecondaryActivePowerKw + transformer.LossActivePowerKw,
            transformer.PrimaryActivePowerKw, 3);
        Assert.Equal(600 + transformer.LossActivePowerKw, output.LoadActivePowerKw + output.TransformerLossActivePowerKw, 3);
        Assert.Equal(transformer.PrimaryActivePowerKw, output.NetExchangeActivePowerKw, 3);
        Assert.True(transformer.LoadingPercent > 60 && transformer.LoadingPercent < 62);
    }

    [Fact]
    public void TransformerBranch_StorageOnSecondaryCanGridFormAndServeLocalLoad()
    {
        using var ess = CreateEss(ConfigWithTransformerBranch(withGridFormingStorage: true));
        var busA = ess.RadialGraph.Bus35Mains;
        var busB = ess.RadialGraph.Bus35;
        busA.LineVoltageV = 0;
        busA.FrequencyHz = 0;
        busB.LineVoltageV = 0;
        busB.FrequencyHz = 0;

        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var branch = Assert.Single(ess.StsBranches);
        var output = branch.GetSnapshot().ProtectedOutput!;
        Assert.True(output.OutputBusEnergized);
        Assert.True(output.LocalGridFormingActive);
        Assert.Equal("LocalGridForming", output.SupplyMode);
        Assert.Equal(600, output.ServedLoadActivePowerKw, 3);
        Assert.Equal(0, output.UnservedLoadActivePowerKw, 3);
        var transformer = Assert.Single(output.Transformers);
        Assert.True(transformer.SecondaryBusEnergized);
        Assert.Equal(690, transformer.SecondaryLineVoltageV, 3);
        Assert.True(transformer.LossActivePowerKw > 0);
        Assert.Equal(0, transformer.PrimaryActivePowerKw, 3);
        Assert.Equal(-transformer.LossActivePowerKw, transformer.SecondaryActivePowerKw, 3);
        Assert.Equal(600 + transformer.LossActivePowerKw, output.StorageDischargePowerKw, 3);
        Assert.Equal(0, output.NetExchangeActivePowerKw, 3);
    }

    [Fact]
    public void TransformerBranch_PvOnSecondaryReducesTransformerFlowAndLosses()
    {
        var pv = new StsOutputPvConfig
        {
            Id = "pv690",
            Name = "690V光伏",
            Unit = new PvUnitRuntimeConfig
            {
                Name = "690V光伏",
                InverterCount = 1,
                StringCount = 16,
                ModulesPerString = 30,
                InverterRatedPowerKw = 320,
                InverterMaxPowerKw = 320,
                InverterRatedReactivePowerKvar = 0
            }
        };
        using var ess = CreateEss(ConfigWithTransformerBranch(
            withGridFormingStorage: false, pvOnSecondary: pv));
        var branch = Assert.Single(ess.StsBranches);
        var device = Assert.Single(branch.OutputNetwork!.PvDevices);
        device.SetPlaneIrradianceWm2(200);
        device.ArrayA.SetAmbientTemperatureC(25);
        device.ArrayB.SetAmbientTemperatureC(25);
        var busA = ess.RadialGraph.Bus35Mains;
        var busB = ess.RadialGraph.Bus35;
        busA.LineVoltageV = 35000;
        busA.FrequencyHz = 50;
        busB.LineVoltageV = 0;
        busB.FrequencyHz = 0;

        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var output = branch.GetSnapshot().ProtectedOutput!;
        Assert.True(output.PvAvailableActivePowerKw > 0);
        Assert.Equal(output.PvAvailableActivePowerKw, output.PvUsedActivePowerKw, 3);
        var transformer = Assert.Single(output.Transformers);
        Assert.Equal(600 - output.PvUsedActivePowerKw, transformer.SecondaryActivePowerKw, 3);
        Assert.Equal(transformer.SecondaryActivePowerKw + transformer.LossActivePowerKw,
            transformer.PrimaryActivePowerKw, 3);
        Assert.Equal(transformer.PrimaryActivePowerKw, output.NetExchangeActivePowerKw, 3);
    }

    [Fact]
    public void ProtectedStorageAndPv_ExposeDetailedSnapshots_AndRespondToControls()
    {
        var pv = new StsOutputPvConfig
        {
            Id = "pv-direct-1",
            Name = "受保护光伏1",
            Unit = new PvUnitRuntimeConfig
            {
                Name = "受保护光伏1",
                InverterCount = 1,
                StringCount = 16,
                ModulesPerString = 30,
                InverterRatedPowerKw = 320,
                InverterMaxPowerKw = 352,
                InverterRatedReactivePowerKvar = 320
            }
        };
        using var ess = CreateEss(ConfigWithNetwork(
            loadKw: 100, storageSoc: 0.5, autoBalance: true, allowReverse: true, pvs: pv));
        var branch = Assert.Single(ess.StsBranches);
        var net = branch.OutputNetwork!;
        var busA = ess.RadialGraph.UnitBuses690[0];
        busA.LineVoltageV = 690;
        busA.FrequencyHz = 50;

        string storageId = Assert.Single(net.LastSnapshot.Storages).Id;
        Assert.True(net.TrySetStorageSoc(storageId, 65, out _));
        Assert.True(net.TrySetStoragePower(storageId, 50, out _));
        Assert.True(net.TrySetStorageReactive(storageId, 10, out _));
        Assert.True(net.TrySetPvClimate("pv-direct-1", 30, 80, out _));
        Assert.True(net.TrySetPvMaxDischarge("pv-direct-1", true, 120, out _));

        ess.RadialGraph.StepStsBranches(T0, TimeSpan.FromSeconds(1));
        var snap = branch.GetSnapshot().ProtectedOutput!;
        var storageSnap = Assert.Single(snap.Storages);
        Assert.True(storageSnap.Running);
        Assert.Equal(50, storageSnap.DischargePowerKw, 1);
        Assert.Equal(50, storageSnap.TargetActivePowerKw!.Value, 1);
        Assert.Equal(10, storageSnap.TargetReactivePowerKvar, 1);
        Assert.InRange(storageSnap.Soc, 0.64, 0.66);

        var pvSnap = Assert.Single(snap.PvUnits);
        Assert.Equal("pv-direct-1", pvSnap.Id);
        Assert.True(pvSnap.Running);
        Assert.True(pvSnap.DischargeCapEnabled);
        Assert.Equal(120, pvSnap.DischargeCapKw, 1);
        Assert.NotNull(pvSnap.ArrayA);
        Assert.Equal(30, pvSnap.ArrayA!.AmbientTemperatureC, 1);
        Assert.Equal(80, pvSnap.ArrayA.IncidenceAngleDeg, 1);

        Assert.True(net.TrySetStorageRunning(storageId, false, out _));
        Assert.True(net.TrySetPvRunning("pv-direct-1", false, out _));
        ess.RadialGraph.StepStsBranches(T0.AddSeconds(1), TimeSpan.FromSeconds(1));
        var stopped = branch.GetSnapshot().ProtectedOutput!;
        Assert.False(Assert.Single(stopped.Storages).Running);
        Assert.Equal(0, Assert.Single(stopped.Storages).DischargePowerKw, 3);
        Assert.False(Assert.Single(stopped.PvUnits).Running);

        string loadId = Assert.Single(stopped.Loads).Id;
        Assert.True(net.TrySetLoadPower(loadId, 240, 35, out _));
        var afterLoad = branch.GetSnapshot().ProtectedOutput!;
        Assert.Equal(240, afterLoad.LoadActivePowerKw, 1);
        Assert.Equal(35, afterLoad.LoadReactivePowerKvar, 1);
        Assert.Equal(240, Assert.Single(afterLoad.Loads).ActivePowerKw, 1);
        Assert.Equal(35, Assert.Single(afterLoad.Loads).ReactivePowerKvar, 1);
        Assert.False(net.TrySetLoadPower(loadId, -10, null, out _));
    }
}
