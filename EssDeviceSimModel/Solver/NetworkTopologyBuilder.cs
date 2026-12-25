using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Solver
{
    public static class NetworkTopologyBuilder
    {
        public static ElectricalNetwork Build(
            SimulatorConfig simCfg,
            PcsPhysicalConfig pcsCfg,
            TransformerConfig mainTransCfg,
            UnitTransformerConfig unitTransCfg,
            LoadConfig loadCfg,
            PccConfig pccCfg,
            BreakerConfig? breakerCfg = null,
            MeterConfig? meterCfg = null,
            IReadOnlyList<BmsRackDevice>? bmsRackDevices = null,
            IReadOnlyList<PcsDevice>? externalPcsDevices = null,
            TransformerDevice? externalMainTransformer = null,
            IReadOnlyList<TransformerDevice>? externalUnitTransformers = null,
            IReadOnlyList<IReadOnlyList<DualEarTransformerDevice>>? externalDualEars = null,
            LoadDevice? externalLoadDevice = null,
            MeterSimulator? externalPccMeter = null,
            EnergyStorageSystem? legacyEss = null,
            IReadOnlyList<int>? pcsPerUnit = null)
        {
            breakerCfg ??= new BreakerConfig();
            meterCfg ??= new MeterConfig();

            int unitCount = simCfg.EffectiveEssUnitCount;

            var gridConfig = new GridConfig
            {
                NominalLineVoltageV = pccCfg.NominalLineVoltage,
                ShortCircuitMva = pccCfg.ShortCircuitMva,
                MaxVoltageShiftPercent = pccCfg.MaxVoltageShiftPercent,
                ReactiveVoltageInfluenceCoefficient = pccCfg.ReactiveVoltageInfluenceCoefficient,
                Connection = ThreePhaseConnection.Star
            };

            var mainTransDeviceCfg = TransformerDeviceFactory.CreateConfig(mainTransCfg);
            var unitTransDeviceCfg = TransformerDeviceFactory.CreateConfig(unitTransCfg);

            var loadDeviceCfg = new LoadDeviceConfig
            {
                ActivePowerKw = loadCfg.ActivePowerPlan,
                ReactivePowerKvar = loadCfg.ReactivePowerPlan,
                Connection = ThreePhaseConnection.Star
            };

            var stationSectionDefs = ResolveStationSectionDefs(simCfg, mainTransCfg);
            bool multiStationSections = stationSectionDefs.Count > 1;
            var unitSectionIndices = BuildUnitSectionIndices(simCfg, unitCount, stationSectionDefs.Count);

            var topology = BuildTopology(
                unitCount, pccCfg, unitTransCfg, meterCfg.PccMeter.SourceBusId, mainTransCfg.Present,
                stationSectionDefs, unitSectionIndices);
            var dcLinks = BuildDcLinks(unitCount, pcsPerUnit);

            var grid = new GridSimulator("grid", gridConfig);
            var mainBreaker = new BreakerSimulator("main_breaker", breakerCfg.Main);
            var sectionRuntime = new List<StationSectionRuntime>();
            TransformerDevice mainTransformer = null!;
            for (int s = 0; s < stationSectionDefs.Count; s++)
            {
                var def = stationSectionDefs[s];
                var xfCfg = s == 0 ? mainTransDeviceCfg : TransformerDeviceFactory.CreateConfig(def.Transformer);
                string deviceId = s == 0 ? "main_transformer" : $"station_transformer_s{s + 1}";
                var transformer = s == 0 && externalMainTransformer != null
                    ? externalMainTransformer
                    : TransformerDeviceFactory.Create(deviceId, xfCfg);
                if (s == 0)
                    mainTransformer = transformer;
                sectionRuntime.Add(new StationSectionRuntime
                {
                    Index = s,
                    BusId = RuntimeBusIds.StationSection(s),
                    Name = def.Name,
                    TransformerNodeId = def.TransformerNodeId,
                    TopologyBusId = def.TopologyBusId,
                    Config = def.Transformer,
                    Transformer = transformer
                });
            }

            var load = externalLoadDevice ?? new LoadDevice("load_35", loadDeviceCfg);
            var meter = externalPccMeter ?? new MeterSimulator("pcc_meter", meterCfg.PccMeter);
            var topologyMeters = new List<MeterSimulator>();
            var meterConfigs = meterCfg.Meters ?? new List<MeterInstanceConfig>();
            for (int i = 0; i < meterConfigs.Count; i++)
            {
                var cfg = meterConfigs[i];
                string id = !string.IsNullOrWhiteSpace(cfg.NodeId)
                    ? $"meter_{cfg.NodeId}"
                    : $"meter_{i + 1}";
                topologyMeters.Add(new MeterSimulator(id, cfg));
            }

            var unitBreakers = new List<BreakerSimulator>();
            var unitTransformers = new List<TransformerDevice>();
            var dualEars = new List<IReadOnlyList<DualEarTransformerDevice>>();
            var splitAssignments = new List<SplitEarAssignment?>();
            var networkPcsDevices = new List<PcsDevice>();
            var bmsDevices = new List<BmsRackDevice>();

            for (int u = 0; u < unitCount; u++)
            {
                unitBreakers.Add(new BreakerSimulator($"unit_breaker_u{u}", breakerCfg.Unit));
                var (baseIdx, pcsCount) = PcsUnitLayout.RangeOfUnit(pcsPerUnit, u);
                var splitCfgs = u < simCfg.Devices.Count
                    ? simCfg.Devices[u].ResolveSplitTransformers()
                    : Array.Empty<SplitTransformerRuntimeConfig>();
                IReadOnlyList<DualEarTransformerDevice> duals =
                    externalDualEars != null && u < externalDualEars.Count
                        ? externalDualEars[u]
                        : CreateDualEars(u, splitCfgs);

                if (duals.Count > 0)
                {
                    dualEars.Add(duals);
                    if (externalUnitTransformers != null && u < externalUnitTransformers.Count)
                        unitTransformers.Add(externalUnitTransformers[u]);
                    else
                        unitTransformers.Add(duals[0].Through);
                    splitAssignments.Add(ToSplitAssignment(splitCfgs, baseIdx, pcsCount));
                }
                else
                {
                    dualEars.Add(Array.Empty<DualEarTransformerDevice>());
                    splitAssignments.Add(null);
                    if (externalUnitTransformers != null && u < externalUnitTransformers.Count)
                        unitTransformers.Add(externalUnitTransformers[u]);
                    else
                        unitTransformers.Add(TransformerDeviceFactory.Create($"unit_transformer_u{u}", unitTransDeviceCfg));
                }

                for (int ch = 0; ch < pcsCount; ch++)
                {
                    int channel = baseIdx + ch;
                    if (externalPcsDevices != null && channel < externalPcsDevices.Count)
                        networkPcsDevices.Add(externalPcsDevices[channel]);
                    else
                        networkPcsDevices.Add(PcsDeviceFactory.Create(
                            $"pcs_u{u}_ch{ch}",
                            PcsDeviceFactory.CreateConfig(pcsCfg, simCfg.Runtime.PcsRamp)));
                    if (bmsRackDevices != null && channel < bmsRackDevices.Count)
                        bmsDevices.Add(bmsRackDevices[channel]);
                    else
                        bmsDevices.Add(new BmsRackDevice($"bms_u{u}_ch{ch}", BmsRackFactory.CreateRack(new Configuration.BmsDeviceConfig())));
                }
            }

            var network = new ElectricalNetwork
            {
                Topology = topology,
                Grid = grid,
                MainBreaker = mainBreaker,
                MainTransformer = mainTransformer,
                StationSections = sectionRuntime,
                UnitStationSectionIndices = unitSectionIndices,
                PvStationSectionIndices = BuildPvSectionIndices(simCfg, stationSectionDefs.Count),
                LoadSourceBusId = multiStationSections ? loadCfg.SourceBusId ?? "" : "",
                Load = load,
                PccMeter = meter,
                Meters = topologyMeters,
                UnitBreakers = unitBreakers,
                UnitTransformers = unitTransformers,
                DualEarTransformers = dualEars,
                SplitEarAssignments = splitAssignments,
                PcsDevices = networkPcsDevices,
                BmsDevices = bmsDevices,
                DcLinks = dcLinks,
                PcsPerUnit = pcsPerUnit ?? Array.Empty<int>(),
                PccLineVoltageV = pccCfg.NominalLineVoltage,
                StationBus35LineVoltageV = pccCfg.StationBusNominalLineVoltage,
                HasMainTransformer = mainTransCfg.Present
            };

            return network;
        }

        private static NetworkTopology BuildTopology(
            int unitCount,
            PccConfig pccCfg,
            UnitTransformerConfig unitTransCfg,
            string? pccMeterSourceBusId,
            bool hasMainTransformer,
            IReadOnlyList<StationSectionRuntimeConfig> stationSections,
            IReadOnlyList<int> unitSectionIndices)
        {
            var config = new ElectricalTopologyConfig
            {
                Version = 1,
                DefaultAcConnection = ThreePhaseConnection.Star,
                DefaultFrequencyHz = 50,
                Buses =
                {
                    new BusDefinition
                    {
                        Id = RuntimeBusIds.Grid,
                        NominalLineVoltageV = pccCfg.NominalLineVoltage,
                        Connection = ThreePhaseConnection.Star,
                        Description = "PCC grid"
                    },
                    new BusDefinition
                    {
                        Id = RuntimeBusIds.AfterMainBreaker,
                        NominalLineVoltageV = pccCfg.NominalLineVoltage,
                        Connection = ThreePhaseConnection.Star
                    },
                    new BusDefinition
                    {
                        Id = RuntimeBusIds.Station35,
                        NominalLineVoltageV = pccCfg.StationBusNominalLineVoltage,
                        Connection = ThreePhaseConnection.Star,
                        Description = "station bus"
                    }
                },
                SeriesLinks =
                {
                    new SeriesLinkDefinition
                    {
                        LinkId = "L_MAIN_BRK",
                        DeviceId = "main_breaker",
                        DeviceKind = ElectricalDeviceKind.Breaker,
                        UpstreamBusId = RuntimeBusIds.Grid,
                        DownstreamBusId = hasMainTransformer
                            ? RuntimeBusIds.AfterMainBreaker
                            : RuntimeBusIds.Station35
                    }
                },
                MeasurementTaps =
                {
                    new MeasurementTapDefinition
                    {
                        MeterDeviceId = "pcc_meter",
                        SourceDeviceId = pccMeterSourceBusId ?? RuntimeBusIds.AfterMainBreaker,
                        SourcePortId = "bus"
                    }
                }
            };

            for (int s = 1; s < stationSections.Count; s++)
            {
                double nominal = stationSections[s].Transformer.SecondaryVoltage > 1.0
                    ? stationSections[s].Transformer.SecondaryVoltage
                    : pccCfg.StationBusNominalLineVoltage;
                config.Buses.Add(new BusDefinition
                {
                    Id = RuntimeBusIds.StationSection(s),
                    NominalLineVoltageV = nominal,
                    Connection = ThreePhaseConnection.Star,
                    Description = stationSections[s].Name
                });
            }

            if (hasMainTransformer)
            {
                for (int s = 0; s < stationSections.Count; s++)
                {
                    config.SeriesLinks.Add(new SeriesLinkDefinition
                    {
                        LinkId = s == 0 ? "L_MAIN_XFMR" : $"L_STATION_XFMR_{s + 1}",
                        DeviceId = s == 0 ? "main_transformer" : $"station_transformer_s{s + 1}",
                        DeviceKind = ElectricalDeviceKind.Transformer,
                        UpstreamBusId = RuntimeBusIds.AfterMainBreaker,
                        DownstreamBusId = RuntimeBusIds.StationSection(s)
                    });
                }
            }

            for (int u = 0; u < unitCount; u++)
            {
                config.Buses.Add(new BusDefinition
                {
                    Id = $"BUS_35_U{u}",
                    NominalLineVoltageV = pccCfg.StationBusNominalLineVoltage,
                    Connection = ThreePhaseConnection.Star
                });

                config.Buses.Add(new BusDefinition
                {
                    Id = $"BUS_690_U{u}",
                    NominalLineVoltageV = unitTransCfg.SecondaryVoltage,
                    Connection = ThreePhaseConnection.Star,
                    Description = $"Unit-{u + 1} 690V bus"
                });

                config.SeriesLinks.Add(new SeriesLinkDefinition
                {
                    LinkId = $"L_UNIT{u}_BRK",
                    DeviceId = $"unit_breaker_u{u}",
                    DeviceKind = ElectricalDeviceKind.Breaker,
                    UpstreamBusId = RuntimeBusIds.StationSection(
                        u < unitSectionIndices.Count ? unitSectionIndices[u] : 0),
                    DownstreamBusId = $"BUS_35_U{u}"
                });

                config.SeriesLinks.Add(new SeriesLinkDefinition
                {
                    LinkId = $"L_UNIT{u}_XFMR",
                    DeviceId = $"unit_transformer_u{u}",
                    DeviceKind = ElectricalDeviceKind.Transformer,
                    UpstreamBusId = $"BUS_35_U{u}",
                    DownstreamBusId = $"BUS_690_U{u}"
                });
            }

            return ElectricalTopologyFactory.FromConfig(config);
        }

        private static List<StationSectionRuntimeConfig> ResolveStationSectionDefs(
            SimulatorConfig simCfg, TransformerConfig mainTransCfg)
        {
            var configured = simCfg.StationSections ?? new List<StationSectionRuntimeConfig>();
            if (configured.Count == 0)
            {
                return new List<StationSectionRuntimeConfig>
                {
                    new()
                    {
                        Index = 0,
                        Name = "站用主变",
                        BusId = RuntimeBusIds.Station35,
                        Transformer = mainTransCfg
                    }
                };
            }

            var ordered = configured.OrderBy(s => s.Index).ToList();
            var defs = new List<StationSectionRuntimeConfig>();
            for (int i = 0; i < ordered.Count; i++)
            {
                var src = ordered[i];
                defs.Add(new StationSectionRuntimeConfig
                {
                    Index = i,
                    Name = string.IsNullOrWhiteSpace(src.Name) ? $"站用分段 {i + 1}" : src.Name,
                    TransformerNodeId = src.TransformerNodeId ?? "",
                    TopologyBusId = src.TopologyBusId ?? "",
                    BusId = RuntimeBusIds.StationSection(i),
                    // 第一段始终采用主 Transformer 配置（Program 的 PostConfigure/appsettings 覆盖入口）。
                    Transformer = i == 0 ? mainTransCfg : src.Transformer ?? new TransformerConfig()
                });
            }
            return defs;
        }

        private static List<int> BuildUnitSectionIndices(
            SimulatorConfig simCfg, int unitCount, int sectionCount)
        {
            var result = new List<int>();
            for (int u = 0; u < unitCount; u++)
            {
                int index = simCfg.Devices != null && u < simCfg.Devices.Count
                    ? simCfg.Devices[u].StationSectionIndex
                    : 0;
                result.Add(Math.Clamp(index, 0, Math.Max(0, sectionCount - 1)));
            }
            return result;
        }

        private static List<int> BuildPvSectionIndices(
            SimulatorConfig simCfg, int sectionCount)
        {
            var result = new List<int>();
            if (simCfg.PvUnits == null)
                return result;
            foreach (var pv in simCfg.PvUnits)
                result.Add(Math.Clamp(pv.StationSectionIndex, 0, Math.Max(0, sectionCount - 1)));
            return result;
        }

        private static List<DcLink> BuildDcLinks(int unitCount, IReadOnlyList<int>? pcsPerUnit)
        {
            var links = new List<DcLink>();
            for (int u = 0; u < unitCount; u++)
            {
                int pcsCount = PcsUnitLayout.CountOfUnit(pcsPerUnit, u);
                for (int ch = 0; ch < pcsCount; ch++)
                {
                    links.Add(new DcLink
                    {
                        LinkId = $"DC_U{u}_CH{ch}",
                        PcsDeviceId = $"pcs_u{u}_ch{ch}",
                        BmsDeviceId = $"bms_u{u}_ch{ch}",
                        DefaultClosed = true,
                        IsClosed = true
                    });
                }
            }

            return links;
        }

        private static IReadOnlyList<DualEarTransformerDevice> CreateDualEars(
            int unitIndex, IReadOnlyList<SplitTransformerRuntimeConfig> splitCfgs)
        {
            var list = new List<DualEarTransformerDevice>();
            for (int t = 0; t < splitCfgs.Count; t++)
            {
                string id = t == 0 ? $"unit_transformer_u{unitIndex}" : $"unit_transformer_u{unitIndex}_t{t}";
                list.Add(TransformerDeviceFactory.CreateDualEar(id, splitCfgs[t]));
            }

            return list;
        }

        private static SplitEarAssignment ToSplitAssignment(
            IReadOnlyList<SplitTransformerRuntimeConfig> splitCfgs, int baseIdx, int pcsCount)
        {
            var taken = new HashSet<int>();
            var transformers = new List<SplitXfmrEarChannels>();
            foreach (var splitCfg in splitCfgs)
            {
                var left = new List<int>();
                var right = new List<int>();
                foreach (var i in splitCfg.RightEarPcsIndices)
                {
                    int global = baseIdx + i;
                    if (i < 0 || i >= pcsCount || !taken.Add(global))
                        continue;
                    right.Add(global);
                }

                foreach (var i in splitCfg.LeftEarPcsIndices)
                {
                    int global = baseIdx + i;
                    if (i < 0 || i >= pcsCount || !taken.Add(global))
                        continue;
                    left.Add(global);
                }

                transformers.Add(new SplitXfmrEarChannels { LeftChannels = left, RightChannels = right });
            }

            if (transformers.Count > 0)
            {
                var firstLeft = transformers[0].LeftChannels.ToList();
                for (int ch = 0; ch < pcsCount; ch++)
                {
                    int global = baseIdx + ch;
                    if (taken.Add(global))
                        firstLeft.Add(global);
                }

                transformers[0] = new SplitXfmrEarChannels
                {
                    LeftChannels = firstLeft,
                    RightChannels = transformers[0].RightChannels
                };
            }

            return new SplitEarAssignment { Transformers = transformers };
        }
    }
}
