using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Solver;
using EssSimulator.EssSimModelApi.ElectricMeter;
using EssSimulator.EssSimModelApi.Mappers;

namespace EssSimulator.Tests.Solver;

public class MeterBusSamplerTests
{
    private static EnergyStorageSystem CreateEss(string? sourceBusId)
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
        return new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig
            {
                PccMeter = new MeterInstanceConfig { SourceBusId = sourceBusId }
            });
    }

    [Fact]
    public void MainBreakerOpen_MeterOnAfterBreakerBus_ReportsZeroVoltage_GridStaysLive()
    {
        using var ess = CreateEss(RuntimeBusIds.AfterMainBreaker);
        var step = TimeSpan.FromMilliseconds(200);
        ess.SetMainBreakerClosed(true);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);
        Assert.True(ess.ElectricalNetwork.PccMeter.Telemetry.Primary.LineVoltageV > 1000);

        ess.SetMainBreakerClosed(false);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        Assert.Equal(0, ess.ElectricalNetwork.PccMeter.Telemetry.Primary.LineVoltageV);
        Assert.Equal(0, ess.ElectricalNetwork.PccMeter.Telemetry.Primary.LineCurrentA);
        Assert.True(ess.ElectricalNetwork.Grid.Port.Output.Ac!.Internal.LineVoltageV > 200_000);

        var em = new EmData();
        double fwd = 0, rev = 0;
        EmMapper.MapEssToEmData(ess, em, step, ref fwd, ref rev);
        Assert.Equal(0, em.LineVoltageAB);
    }

    [Fact]
    public void MainBreakerOpen_MeterOnGridBus_KeepsGridVoltage()
    {
        using var ess = CreateEss(RuntimeBusIds.Grid);
        var step = TimeSpan.FromMilliseconds(200);
        ess.SetMainBreakerClosed(true);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        ess.SetMainBreakerClosed(false);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        Assert.InRange(ess.ElectricalNetwork.PccMeter.Telemetry.Primary.LineVoltageV, 210_000, 230_000);
        Assert.Equal(0, ess.ElectricalNetwork.PccLineVoltageV);
    }

    [Fact]
    public void Sample_AfterMainBreaker_hits_graph_not_port_fallback()
    {
        using var ess = CreateEss(RuntimeBusIds.AfterMainBreaker);
        var step = TimeSpan.FromMilliseconds(200);
        ess.SetMainBreakerClosed(true);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        Assert.NotNull(ess.RadialGraph);
        var sampled = MeterBusSampler.Sample(
            ess.ElectricalNetwork, ess.RadialGraph, RuntimeBusIds.AfterMainBreaker, 50);

        Assert.Equal(ess.RadialGraph.BusAfterMainBreaker.LineVoltageV, sampled.LineVoltageV, 1);
        Assert.True(sampled.LineVoltageV > 1000);
    }

    [Fact]
    public void Sample_unknown_bus_with_graph_returns_zero_not_after_breaker()
    {
        using var ess = CreateEss(RuntimeBusIds.AfterMainBreaker);
        var step = TimeSpan.FromMilliseconds(200);
        ess.SetMainBreakerClosed(true);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        var after = MeterBusSampler.Sample(
            ess.ElectricalNetwork, ess.RadialGraph, RuntimeBusIds.AfterMainBreaker, 50);
        Assert.True(after.LineVoltageV > 1000);

        var unknown = MeterBusSampler.Sample(
            ess.ElectricalNetwork, ess.RadialGraph, "BUS_DOES_NOT_EXIST", 50);
        Assert.Equal(0, unknown.LineVoltageV);
        Assert.Equal(0, unknown.LineCurrentA);
        Assert.NotEqual(after.LineVoltageV, unknown.LineVoltageV);
    }

    [Fact]
    public void PlantEngine_samples_each_topology_meter_independently_from_its_source_bus()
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
                        SourceBusId = RuntimeBusIds.Station35,
                        Direction = MeterDirection.Reverse
                    }
                }
            });
        ess.SetMainBreakerClosed(true);
        var step = TimeSpan.FromMilliseconds(200);
        ess.PlantEngine.Step(DateTime.UtcNow, step, step);

        Assert.Equal(2, ess.ElectricalNetwork.Meters.Count);
        var m220 = ess.ElectricalNetwork.Meters[0];
        var m35 = ess.ElectricalNetwork.Meters[1];
        Assert.InRange(m220.Telemetry.Primary.LineVoltageV, 210_000, 230_000);
        Assert.InRange(m35.Telemetry.Primary.LineVoltageV, 33_000, 37_000);
        Assert.NotEqual(m220.Telemetry.Primary.LineVoltageV, m35.Telemetry.Primary.LineVoltageV);

        var em220 = new EmData();
        EmMapper.MapMeterToEmData(m220, em220);
        Assert.InRange(em220.LineVoltageAB, 210_000, 230_000);
        Assert.Equal(50, em220.Frequency, 1);

        // Reverse 方向只翻转电表读数，不改变母线实际电压。
        Assert.True(m35.Telemetry.Primary.ActivePowerKw <= 0
            || m35.Telemetry.Primary.LineCurrentA <= 0
            || m35.Telemetry.Primary.ReactivePowerKvar <= 0);
        var em35 = new EmData();
        EmMapper.MapMeterToEmData(m35, em35);
        Assert.InRange(em35.LineVoltageAB, 33_000, 37_000);
    }

    private static EnergyStorageSystem CreateTwoSectionEss(LoadConfig load)
    {
        var cfg = new SimulatorConfig
        {
            Devices =
            {
                new EssUnitConfig
                {
                    Name = "Unit-I",
                    StationSectionIndex = 0,
                    Pcs = { new EssSimulator.Configuration.PcsDeviceConfig() },
                    Bms = { new BmsDeviceConfig() }
                },
                new EssUnitConfig
                {
                    Name = "Unit-II",
                    StationSectionIndex = 1,
                    Pcs = { new EssSimulator.Configuration.PcsDeviceConfig() },
                    Bms = { new BmsDeviceConfig() }
                }
            },
            StationSections =
            {
                new StationSectionRuntimeConfig
                {
                    Index = 0, Name = "I段", BusId = RuntimeBusIds.Station35,
                    Transformer = new TransformerConfig()
                },
                new StationSectionRuntimeConfig
                {
                    Index = 1, Name = "II段", BusId = RuntimeBusIds.StationSection(1),
                    Transformer = new TransformerConfig()
                }
            }
        };
        return new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig { AcVoltageNominal = 690 },
            new TransformerConfig(),
            new UnitTransformerConfig(),
            load,
            new PccConfig(),
            new MeterConfig
            {
                PccMeter = new MeterInstanceConfig { SourceBusId = RuntimeBusIds.AfterMainBreaker },
                Meters =
                {
                    new MeterInstanceConfig { NodeId = "m220", Index = 1, Name = "220kV表", SourceBusId = RuntimeBusIds.AfterMainBreaker },
                    new MeterInstanceConfig { NodeId = "m35a", Index = 2, Name = "35kV I段表", SourceBusId = RuntimeBusIds.Station35 },
                    new MeterInstanceConfig { NodeId = "m35b", Index = 3, Name = "35kV II段表", SourceBusId = RuntimeBusIds.StationSection(1) }
                }
            });
    }

    [Fact]
    public void Multi_section_load_on_after_breaker_is_seen_by_pcc_meter_but_not_section_meters()
    {
        using var ess = CreateTwoSectionEss(new LoadConfig
        {
            ActivePowerPlan = -100,
            ReactivePowerPlan = -20,
            SourceBusId = RuntimeBusIds.AfterMainBreaker
        });
        ess.SetMainBreakerClosed(true);
        var step = TimeSpan.FromMilliseconds(200);
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 5; i++)
        {
            time = time.Add(step);
            ess.PlantEngine.Step(time, step, step);
        }

        var m220 = ess.ElectricalNetwork.Meters[0].Telemetry.Primary;
        var mSec0 = ess.ElectricalNetwork.Meters[1].Telemetry.Primary;
        var mSec1 = ess.ElectricalNetwork.Meters[2].Telemetry.Primary;
        Assert.InRange(m220.LineVoltageV, 210_000, 230_000);
        Assert.InRange(Math.Abs(m220.ActivePowerKw), 95, 110);
        Assert.InRange(mSec0.LineVoltageV, 33_000, 37_000);
        Assert.InRange(mSec1.LineVoltageV, 33_000, 37_000);
        Assert.InRange(Math.Abs(mSec0.ActivePowerKw), 0, 1);
        Assert.InRange(Math.Abs(mSec1.ActivePowerKw), 0, 1);
        Assert.InRange(Math.Abs(mSec0.LineCurrentA), 0, 0.05);
        Assert.InRange(Math.Abs(mSec1.LineCurrentA), 0, 0.05);
    }

    [Fact]
    public void Multi_section_meters_report_each_transformers_downstream_pcs_power()
    {
        using var ess = CreateTwoSectionEss(new LoadConfig());
        ess.SetMainBreakerClosed(true);
        for (int i = 0; i < 2; i++)
            ess.SetBmsPcsLinked(i, true);

        var step = TimeSpan.FromMilliseconds(200);
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        time = time.Add(step);
        ess.PlantEngine.Step(time, step, step);

        var pcs0 = ess._pcsList[0];
        pcs0.SyncExternalRunCommand(true);
        pcs0.UpdateGridState(690, 50, true);
        pcs0.TransitionToMode(OperationMode.Normal);
        pcs0.TransitionToGMode(GridMode.GridConnected);
        pcs0.SetPowerCommand(100, 0);
        for (int i = 0; i < 40; i++)
        {
            time = time.Add(step);
            ess.PlantEngine.Step(time, step, step);
        }

        var network = ess.ElectricalNetwork;
        Assert.Equal(2, network.StationSections.Count);
        Assert.Equal(new[] { 0, 1 }, network.UnitStationSectionIndices.ToArray());
        var m220 = network.Meters[0].Telemetry.Primary;
        var mSec0 = network.Meters[1].Telemetry.Primary;
        var mSec1 = network.Meters[2].Telemetry.Primary;

        Assert.True(Math.Abs(mSec0.ActivePowerKw) > 50,
            $"I段表应测得本段 PCS 功率，实际 {mSec0.ActivePowerKw:F3} kW");
        Assert.InRange(Math.Abs(mSec1.ActivePowerKw), 0, 1);
        Assert.True(Math.Abs(mSec0.LineCurrentA) > 1,
            $"I段表电流应非零，实际 {mSec0.LineCurrentA:F4} A");
        Assert.InRange(Math.Abs(mSec1.LineCurrentA), 0, 0.05);
        Assert.True(Math.Abs(mSec0.ActivePowerKw - mSec1.ActivePowerKw) > 50);
        Assert.InRange(m220.ActivePowerKw, -110, 110);
        Assert.True(Math.Abs(m220.ActivePowerKw) > 50);
    }
}
