using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.EssSimModelApi.EnergyManagementSystem;
using EssSimulator.Web;
using Xunit;

namespace EssSimulator.Tests.Web;

public class MainLineEnricherTests : SimulatorHostTestBase
{
    [Fact]
    public void ResolveEssChannelCount_zero_when_pv_only()
    {
        Assert.Equal(0, MainLineEnricher.ResolveEssChannelCount(pcsCount: 0, pvCount: 2));
        Assert.Equal(0, MainLineEnricher.ResolveEssUnitCount(0));
    }

    [Fact]
    public void ResolveEssChannelCount_keeps_pcs_when_mixed_plant()
    {
        Assert.Equal(4, MainLineEnricher.ResolveEssChannelCount(pcsCount: 4, pvCount: 2));
        Assert.Equal(2, MainLineEnricher.ResolveEssUnitCount(4));
    }

    [Fact]
    public void ResolveEssChannelCount_falls_back_to_one_channel_when_plant_empty()
    {
        Assert.Equal(1, MainLineEnricher.ResolveEssChannelCount(pcsCount: 0, pvCount: 0));
        Assert.Equal(1, MainLineEnricher.ResolveEssUnitCount(1));
    }

    [Fact]
    public void EnrichUnit_builds_one_channel_per_slot_beyond_two()
    {
        // 单机组 4 PCS：每个槽位都应产出运行时通道，不再被 A/B 双通道截断
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    Pcs =
                    {
                        new EssSimulator.Configuration.PcsDeviceConfig(),
                        new EssSimulator.Configuration.PcsDeviceConfig(),
                        new EssSimulator.Configuration.PcsDeviceConfig(),
                        new EssSimulator.Configuration.PcsDeviceConfig()
                    }
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);

        var channels = new List<PcsChannelSnapshot?>();
        for (int s = 0; s < 4; s++)
            channels.Add(new PcsChannelSnapshot(s, 0, s, default, 0, 0, 690, 0, 50, "GridConnected", "Inactive", false));
        var snap = new MainLineSnapshot
        {
            Units = new List<UnitBranchSnapshot>
            {
                new UnitBranchSnapshot(0, true, false, default, default, null, channels)
            }
        };

        var vm = MainLineEnricher.Build(snap, channelCountOverride: 4);

        var unit = Assert.Single(vm.Units);
        Assert.Equal(4, unit.Channels.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, unit.Channels.Select(c => c.PcsNumber).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4 }, unit.Channels.Select(c => c.EmuUnitNumber).ToArray());
        Assert.All(unit.Channels, c =>
        {
            Assert.Equal("yt0", c.ActivePowerYtPoint);
            Assert.Equal("yt1", c.ReactivePowerYtPoint);
        });
        Assert.Equal(new[] { 0, 1, 2, 3 }, unit.Channels.Select(c => c.SlotInUnit).ToArray());
        Assert.Equal(4, unit.PcsChannels.Count);
    }

    [Fact]
    public void EnrichUnit_exposes_unit_breaker_meter_presence_flags()
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    HasUnitBreaker = false,
                    HasUnitMeter = false,
                    Pcs = { new EssSimulator.Configuration.PcsDeviceConfig() }
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 380 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);

        var snap = new MainLineSnapshot
        {
            Units = new List<UnitBranchSnapshot>
            {
                new UnitBranchSnapshot(0, true, false, default, default, null,
                    new List<PcsChannelSnapshot?>
                    {
                        new(0, 0, 0, default, 0, 0, 380, 0, 50, "GridConnected", "Inactive", false)
                    })
            }
        };

        var vm = MainLineEnricher.Build(snap, channelCountOverride: 1, simCfg: cfg);

        var unit = Assert.Single(vm.Units);
        Assert.False(unit.HasUnitBreaker);
        Assert.False(unit.HasUnitMeter);
    }

    [Fact]
    public void EnrichUnit_copies_emu_meter_and_transformer_mirrors()
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    Pcs =
                    {
                        new EssSimulator.Configuration.PcsDeviceConfig(),
                        new EssSimulator.Configuration.PcsDeviceConfig()
                    }
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);

        var emu = new EnergyManagementData();
        emu.ElectricityMeter.LineVoltageAB = 690f;
        emu.ElectricityMeter.LineVoltageBC = 691f;
        emu.ElectricityMeter.LineVoltageCA = 692f;
        emu.ElectricityMeter.PhaseACurrent = 10f;
        emu.ElectricityMeter.PhaseBCurrent = 11f;
        emu.ElectricityMeter.PhaseCCurrent = 12f;
        emu.ElectricityMeter.TotalActivePower = 200f;
        emu.ElectricityMeter.TotalReactivePower = 30f;
        emu.ElectricityMeter.PowerFactor = 0.98f;
        emu.ElectricityMeter.Frequency = 50f;
        emu.Transformers.Add(new TransformerMirrorData
        {
            LoadFraction = 0.4f,
            OilTemperatureC = 48f,
            ActivePowerKw = 210f,
            ReactivePowerKvar = 15f
        });
        SimulatorHost.Instance.RegisterEmu(1, emu);

        var channels = new List<PcsChannelSnapshot?>
        {
            new PcsChannelSnapshot(0, 0, 0, default, 0, 0, 690, 0, 50, "GridConnected", "Inactive", false),
            new PcsChannelSnapshot(1, 0, 1, default, 0, 0, 690, 0, 50, "GridConnected", "Inactive", false)
        };
        var snap = new MainLineSnapshot
        {
            Units = new List<UnitBranchSnapshot>
            {
                new UnitBranchSnapshot(0, true, false, default, default, null, channels)
            }
        };

        var vm = MainLineEnricher.Build(snap, channelCountOverride: 2);
        var unit = Assert.Single(vm.Units);
        Assert.Equal(690, unit.UnitMeterThreePhase.LineVoltageAB, 3);
        Assert.Equal(691, unit.UnitMeterThreePhase.LineVoltageBC, 3);
        Assert.Equal(10, unit.UnitMeterThreePhase.PhaseACurrent, 3);
        Assert.Equal(200, unit.UnitMeterActivePowerKw, 3);
        Assert.Equal(30, unit.UnitMeterReactivePowerKvar, 3);
        Assert.Equal(0.98, unit.UnitMeterPowerFactor, 3);
        Assert.Equal(50, unit.UnitMeterFrequencyHz, 3);
        Assert.Equal(0.4, unit.UnitTransformerLoadFraction, 3);
        Assert.Equal(48, unit.UnitTransformerOilTemperatureC, 3);
        Assert.Equal(210, unit.UnitTransformerActivePowerKw, 3);
        Assert.Equal(15, unit.UnitTransformerReactivePowerKvar, 3);
    }

    [Fact]
    public void Build_copies_svg_card_fields()
    {
        var vm = MainLineEnricher.Build(new MainLineSnapshot
        {
            SvgPresent = true,
            SvgRunState = 1,
            SvgRunCommand = 1,
            SvgReactivePowerKvar = 5000,
            SvgReactiveSetpointKvar = 4800,
            SvgAvailableReactiveUpperKvar = 9000,
            SvgRatedCapacityKvar = 10000
        }, channelCountOverride: 0);

        Assert.True(vm.SvgPresent);
        Assert.Equal(1, vm.SvgRunState);
        Assert.Equal(1, vm.SvgRunCommand);
        Assert.Equal(5000, vm.SvgReactivePowerKvar);
        Assert.Equal(4800, vm.SvgReactiveSetpointKvar);
        Assert.Equal(9000, vm.SvgAvailableReactiveUpperKvar);
        Assert.Equal(10000, vm.SvgRatedCapacityKvar);
    }

    [Fact]
    public void Build_exposes_live_snapshot_for_every_runtime_meter()
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    Pcs =
                    {
                        new EssSimulator.Configuration.PcsDeviceConfig(),
                        new EssSimulator.Configuration.PcsDeviceConfig()
                    }
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig
            {
                PccMeter = new MeterInstanceConfig { SourceBusId = RuntimeBusIds.AfterMainBreaker },
                Meters =
                {
                    new MeterInstanceConfig
                    {
                        NodeId = "m220", Index = 1, Name = "220kV表",
                        SourceBusId = RuntimeBusIds.AfterMainBreaker
                    },
                    new MeterInstanceConfig
                    {
                        NodeId = "m35", Index = 2, Name = "35kV表",
                        SourceBusId = RuntimeBusIds.Station35
                    }
                }
            });
        SimulatorHost.Instance.RegisterEss(ess);
        ess.SetMainBreakerClosed(true);
        var step = TimeSpan.FromMilliseconds(200);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        var vm = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1);

        Assert.Equal(2, vm.Meters.Count);
        var m220 = Assert.Single(vm.Meters, m => m.NodeId == "m220");
        var m35 = Assert.Single(vm.Meters, m => m.NodeId == "m35");
        Assert.Equal("220kV表", m220.Name);
        Assert.Equal(RuntimeBusIds.AfterMainBreaker, m220.SourceBusId);
        Assert.InRange(m220.LineVoltageV, 210_000, 230_000);
        Assert.InRange(m35.LineVoltageV, 33_000, 37_000);
        Assert.Equal(35_000d / Math.Sqrt(3), m35.ThreePhase.PhaseAVoltage, 1);
    }

    [Fact]
    public void Build_exposes_each_station_section_and_its_transformer_flow()
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    Name = "Unit-I", StationSectionIndex = 0,
                    Pcs = { new EssSimulator.Configuration.PcsDeviceConfig() },
                    Bms = { new BmsDeviceConfig() }
                },
                new EssUnitConfig
                {
                    Name = "Unit-II", StationSectionIndex = 1,
                    Pcs = { new EssSimulator.Configuration.PcsDeviceConfig() },
                    Bms = { new BmsDeviceConfig() }
                }
            },
            StationSections =
            {
                new StationSectionRuntimeConfig
                {
                    Index = 0, Name = "主变1", BusId = RuntimeBusIds.Station35,
                    Transformer = new TransformerConfig()
                },
                new StationSectionRuntimeConfig
                {
                    Index = 1, Name = "主变2", BusId = RuntimeBusIds.StationSection(1),
                    Transformer = new TransformerConfig()
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);
        ess.SetMainBreakerClosed(true);
        var step = TimeSpan.FromMilliseconds(200);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        var vm = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1);

        Assert.Equal(2, vm.StationSections.Count);
        Assert.Equal(new[] { "主变1", "主变2" }, vm.StationSections.Select(s => s.Name).ToArray());
        Assert.Equal(new[] { RuntimeBusIds.Station35, RuntimeBusIds.StationSection(1) },
            vm.StationSections.Select(s => s.BusId).ToArray());
        Assert.Equal(new[] { 1, 2 }, vm.StationSections.Select(s => s.Index).ToArray());
        Assert.All(vm.StationSections, s =>
        {
            Assert.InRange(s.BusVoltageV, 33_000, 37_000);
            Assert.InRange(s.SecondaryVoltageV, 33_000, 37_000);
        });
    }

    [Fact]
    public void Build_exposes_sts_branch_snapshots_with_topology_node_ids()
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig(),
                new EssUnitConfig()
            },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    TopologyNodeId = "sts-node-1",
                    SourceABusId = RuntimeBusIds.Unit690(0),
                    SourceBBusId = RuntimeBusIds.Unit690(1),
                    ProtectedLoadActivePowerKw = 600,
                    ProtectedLoadReactivePowerKvar = 100,
                    Device = new StsDeviceConfig
                    {
                        Name = "关键负荷 STS",
                        VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
                        RatedCurrentA = 2000
                    },
                    OutputNetwork = new EssSimulator.Configuration.StsProtectedOutputNetworkConfig
                    {
                        BusId = "protected-bus",
                        Name = "关键负荷保护母线",
                        Loads = { new EssSimulator.Configuration.StsOutputLoadConfig { Id = "l1", ActivePowerKw = 600, ReactivePowerKvar = 100 } }
                    }
                }
            }
        };
        using var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);

        var vm = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1, simCfg: cfg);

        var branch = Assert.Single(vm.StsBranches);
        Assert.Equal("sts1", branch.BranchId);
        Assert.Equal("sts-node-1", branch.TopologyNodeId);
        Assert.Equal(RuntimeBusIds.Unit690(0), branch.SourceABusId);
        Assert.Equal(RuntimeBusIds.Unit690(1), branch.SourceBBusId);
        Assert.NotNull(branch.Snapshot);
        Assert.NotNull(branch.Snapshot!.ProtectedOutput);
        Assert.Equal(600, branch.Snapshot.ProtectedOutput!.LoadActivePowerKw, 3);
    }

    [Fact]
    public void Build_uses_frozen_runtime_topology_snapshot_instead_of_saved_draft()
    {
        var root = Path.Combine(Path.GetTempPath(), "esssim-mainline-snap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new EssSimulator.Web.Topology.TopologyStore(new TempHostEnv(root));
            var applied = EssSimulator.Web.Topology.TopologyScaffold.BuildRadial(1, name: "运行工程");
            store.SaveNamedProject(applied);
            store.SaveRuntimeTopology(applied);
            store.SaveRuntimeMode(new EssSimulator.Web.Topology.TopologyRuntimeMode
            {
                EngineeringMode = true,
                ActiveProjectId = applied.Id,
                ActiveProjectName = applied.Name
            });

            var vmBefore = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1, topologyStore: store);
            Assert.False(vmBefore.TopologyHasPendingChanges);

            // 模拟组态编辑器中往同一工程里新增 STS 并仅点击「保存工程」（未应用到仿真）
            System.Threading.Thread.Sleep(15);
            var draft = store.LoadNamedProject(applied.Id)!;
            draft.Nodes.Add(new EssSimulator.Web.Topology.TopologyNode
            {
                Id = "draft-sts-1",
                TemplateId = "sts",
                Label = "草稿STS"
            });
            store.SaveProject(draft);

            var vm = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1, topologyStore: store);

            Assert.True(vm.EngineeringMode);
            Assert.NotNull(vm.Topology);
            Assert.DoesNotContain(vm.Topology!.Nodes, n => n.Id == "draft-sts-1");
            Assert.True(vm.TopologyHasPendingChanges);
            Assert.NotNull(vm.TopologyDraftUpdatedAtUtc);
            Assert.NotNull(vm.TopologyRuntimeUpdatedAtUtc);
            Assert.True(vm.TopologyDraftUpdatedAtUtc > vm.TopologyRuntimeUpdatedAtUtc);

            // 重新应用到仿真后，待应用标记应清除
            store.SaveRuntimeTopology(store.LoadNamedProject(applied.Id)!);
            var vmAfterApply = MainLineEnricher.Build(new MainLineSnapshot(), channelCountOverride: 1, topologyStore: store);
            Assert.False(vmAfterApply.TopologyHasPendingChanges);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class TempHostEnv : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public TempHostEnv(string root) => ContentRootPath = root;
        public string ApplicationName { get; set; } = "Test";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; }
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
