using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.Mappers;
using EssSimulator.Protocol.Modbus;
using EssSimulator.Web.Topology;

namespace EssSimulator.Web
{
    /// <summary>为主接线 Web 视图补充 PCS/BMS 展示字段（对齐原 TUI 主接线图信息量）。</summary>
    public static class MainLineEnricher
    {
        public static MainLineViewModel Build(TopologyStore? topologyStore = null, SimulatorConfig? simCfg = null)
        {
            var ess = SimulatorHost.Instance.TryGetEss();
            bool hasStsOrDieselOnly = (ess?.StsBranches.Count ?? 0) > 0
                || ess?.DieselGenerator != null
                || (simCfg?.StsBranches?.Count ?? 0) > 0
                || simCfg?.DieselGenerator != null;
            int channelCount = ResolveEssChannelCount(
                GuiSimDataAccess.GetEssUnitCount(),
                GuiSimDataAccess.GetPvUnitCount(),
                hasStsOrDieselOnly);
            int unitCount = channelCount <= 0 ? 0 : GuiSimDataAccess.GetPhysicalUnitCount();
            var snap = GuiElectricalReader.ReadMainLine(0, unitCount);
            return Build(snap, channelCount, topologyStore, simCfg);
        }

        /// <summary>
        /// 主接线储能支路数：纯光伏或仅含 STS/柴发的工程为 0（不伪造 PCS/BMS）；
        /// 全空配置回退 1，兼容旧 appsettings。
        /// </summary>
        public static int ResolveEssChannelCount(int pcsCount, int pvCount, bool hasStsOrDiesel = false)
        {
            if (pcsCount > 0) return pcsCount;
            if (pvCount > 0 || hasStsOrDiesel) return 0;
            return 1;
        }

        public static int ResolveEssUnitCount(int channelCount) =>
            channelCount <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(channelCount / 2.0));

        public static MainLineViewModel Build(
            MainLineSnapshot snap,
            int? channelCountOverride = null,
            TopologyStore? topologyStore = null,
            SimulatorConfig? simCfg = null)
        {
            var ess = SimulatorHost.Instance.TryGetEss();
            bool hasStsOrDieselOnly = (ess?.StsBranches.Count ?? 0) > 0
                || ess?.DieselGenerator != null
                || (simCfg?.StsBranches?.Count ?? 0) > 0
                || simCfg?.DieselGenerator != null;
            int channelCount = channelCountOverride ?? ResolveEssChannelCount(
                GuiSimDataAccess.GetEssUnitCount(),
                GuiSimDataAccess.GetPvUnitCount(),
                hasStsOrDieselOnly);
            var vm = new MainLineViewModel
            {
                PropagationEnabled = snap.PropagationEnabled,
                MainBreakerClosed = snap.MainBreakerClosed,
                MainBreakerTripped = snap.MainBreakerTripped,
                PccLineVoltageV = snap.PccLineVoltageV,
                StationBus35LineVoltageV = snap.StationBus35LineVoltageV,
                BusGrid = snap.BusGrid,
                Bus35Propagation = snap.Bus35Propagation,
                MeterPrimary = snap.MeterPrimary,
                MainTransformerPrimary = snap.MainTransformerPrimary,
                MainTransformerSecondary = snap.MainTransformerSecondary,
                LoadActivePowerKw = snap.LoadActivePowerKw,
                LoadReactivePowerKvar = snap.LoadReactivePowerKvar,
                LoadActivePowerSetKw = snap.LoadActivePowerSetKw,
                LoadReactivePowerSetKvar = snap.LoadReactivePowerSetKvar,
                SvgPresent = snap.SvgPresent,
                SvgRunState = snap.SvgRunState,
                SvgRunCommand = snap.SvgRunCommand,
                SvgReactivePowerKvar = snap.SvgReactivePowerKvar,
                SvgReactiveSetpointKvar = snap.SvgReactiveSetpointKvar,
                SvgAvailableReactiveUpperKvar = snap.SvgAvailableReactiveUpperKvar,
                SvgRatedCapacityKvar = snap.SvgRatedCapacityKvar,
                GridNominalLineVoltageV = snap.GridNominalLineVoltageV,
                GridNominalFrequencyHz = snap.GridNominalFrequencyHz,
                SystemFrequencyHz = snap.SystemFrequencyHz,
                MeterThreePhase = snap.MeterThreePhase,
                BlackStartSummary = GuiStatusFormatters.BuildBlackStartSwitchSummary(0, channelCount),
                MainBreakerLabel = FormatBreaker(snap.MainBreakerClosed, snap.MainBreakerTripped),
                Units = snap.Units.Select(u => EnrichUnit(u, channelCount, simCfg)).ToList(),
                Meters = ReadMeters(),
                StationSections = ReadStationSections(),
                PvUnits = ReadPvUnits(),
                DieselGenerator = SimulatorHost.Instance.TryGetEss()?.DieselGenerator?.GetSnapshot(),
                StsBranches = ReadStsBranches(simCfg),
                MvBreakerClosed = MvBreakerProtocolState.Copy()
            };

            AttachTopology(vm, topologyStore);
            return vm;
        }

        private static void AttachTopology(MainLineViewModel vm, TopologyStore? store)
        {
            if (store == null) return;
            try
            {
                var mode = store.LoadRuntimeMode();
                if (!mode.EngineeringMode) return;

                // 优先使用「应用到仿真时」冻结的运行态拓扑快照，避免组态编辑保存草稿直接篡改正在运行的主接线图；
                // 旧环境尚未生成快照时再回退读取命名工程 / 当前工程。
                TopologyProject? runtimeProject = store.LoadRuntimeTopology();
                if (runtimeProject != null
                    && !string.IsNullOrWhiteSpace(mode.ActiveProjectId)
                    && !string.Equals(runtimeProject.Id, mode.ActiveProjectId, StringComparison.OrdinalIgnoreCase))
                {
                    runtimeProject = null;
                }
                TopologyProject? draftProject = !string.IsNullOrWhiteSpace(mode.ActiveProjectId)
                    ? store.LoadNamedProject(mode.ActiveProjectId!)
                    : store.LoadProject();
                TopologyProject? project = runtimeProject ?? draftProject ?? store.LoadProject();
                if (project == null || project.Nodes.Count == 0) return;

                vm.EngineeringMode = true;
                vm.Topology = project;
                vm.TopologyTemplates = TopologyTemplates.All.ToList();
                vm.ActiveProjectName = mode.ActiveProjectName ?? project.Name;
                vm.HasTopologyLoad = project.Nodes.Any(n => n.TemplateId == "load");

                if (runtimeProject != null && draftProject != null
                    && string.Equals(runtimeProject.Id, draftProject.Id, StringComparison.OrdinalIgnoreCase)
                    && draftProject.UpdatedAtUtc > runtimeProject.UpdatedAtUtc.AddMilliseconds(1))
                {
                    vm.TopologyHasPendingChanges = true;
                    vm.TopologyDraftUpdatedAtUtc = draftProject.UpdatedAtUtc;
                    vm.TopologyRuntimeUpdatedAtUtc = runtimeProject.UpdatedAtUtc;
                }

                // 工程模式且无负载节点：概览负载冻结为 0，前端置灰不可改
                if (!vm.HasTopologyLoad)
                {
                    vm.LoadActivePowerKw = 0;
                    vm.LoadReactivePowerKvar = 0;
                    vm.LoadActivePowerSetKw = 0;
                    vm.LoadReactivePowerSetKvar = 0;
                }
            }
            catch
            {
                /* 组态附加失败不影响主接线遥测 */
            }
        }

        private static MainLineUnitViewModel EnrichUnit(UnitBranchSnapshot u, int channelCount, SimulatorConfig? simCfg)
        {
            var layout = GuiSimDataAccess.GetPcsPerUnit();
            int baseIdx = EssDeviceSimModel.PcsUnitLayout.BaseIndexOfUnit(layout, u.UnitIndex);
            // 逐槽位构造运行时通道；越界全局通道号截断，避免实时数据 / 控制命令错位
            var channels = new List<MainLineChannelViewModel>();
            for (int s = 0; s < u.PcsChannels.Count; s++)
            {
                int idx = baseIdx + s;
                if (idx >= channelCount) break;
                channels.Add(BuildChannel(idx, u.UnitIndex, s, u.PcsChannels[s]));
            }
            var unitCfg = simCfg?.Devices is { Count: > 0 } devices && u.UnitIndex < devices.Count
                ? devices[u.UnitIndex]
                : null;
            var vm = new MainLineUnitViewModel
            {
                UnitIndex = u.UnitIndex,
                UnitNumber = u.UnitIndex + 1,
                HasUnitBreaker = unitCfg?.HasUnitBreaker ?? true,
                HasUnitMeter = unitCfg?.HasUnitMeter ?? true,
                UnitBreakerClosed = u.UnitBreakerClosed,
                UnitBreakerTripped = u.UnitBreakerTripped,
                UnitBreakerLabel = FormatBreaker(u.UnitBreakerClosed, u.UnitBreakerTripped),
                UnitTransformerPrimary = u.UnitTransformerPrimary,
                UnitTransformerSecondary = u.UnitTransformerSecondary,
                UnitTransformerLine = GuiStatusFormatters.FormatAcPhasorViPhi(u.UnitTransformerSecondary),
                Bus690 = u.Bus690,
                PcsChannels = u.PcsChannels,
                Channels = channels
            };
            FillUnitAuxiliaries(vm, u.UnitIndex);
            return vm;
        }

        private static void FillUnitAuxiliaries(MainLineUnitViewModel vm, int unitIndex0)
        {
            string emu = $"emu{unitIndex0 + 1}";
            vm.UnitMeterThreePhase = new MeterThreePhaseSnapshot(
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.LineVoltageAB"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.LineVoltageBC"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.LineVoltageCA"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseACurrent"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseBCurrent"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseCCurrent"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseAVoltage"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseBVoltage"),
                GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PhaseCVoltage"));
            vm.UnitMeterActivePowerKw = GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.TotalActivePower");
            vm.UnitMeterReactivePowerKvar = GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.TotalReactivePower");
            vm.UnitMeterPowerFactor = GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.PowerFactor");
            vm.UnitMeterFrequencyHz = GuiSimDataAccess.SafeGetDouble($"{emu}.ElectricityMeter.Frequency");
            vm.UnitTransformerLoadFraction = GuiSimDataAccess.SafeGetDouble($"{emu}.Transformers[0].LoadFraction");
            vm.UnitTransformerOilTemperatureC = GuiSimDataAccess.SafeGetDouble($"{emu}.Transformers[0].OilTemperatureC");
            vm.UnitTransformerActivePowerKw = GuiSimDataAccess.SafeGetDouble($"{emu}.Transformers[0].ActivePowerKw");
            vm.UnitTransformerReactivePowerKvar = GuiSimDataAccess.SafeGetDouble($"{emu}.Transformers[0].ReactivePowerKvar");
        }

        /// <summary>
        /// 组态全部三相电表的实时快照：每块表按节点 Id 对应主接线上的表计挂点，
        /// 直接读取独立 MeterSimulator 的采样结果（已在 MeterSimulator 内应用方向/PT/CT）。
        /// </summary>
        private static List<MainLineMeterViewModel> ReadMeters()
        {
            var list = new List<MainLineMeterViewModel>();
            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null)
                return list;
            foreach (var meter in ess.ElectricalNetwork.Meters)
            {
                var cfg = meter.Config;
                var p = meter.Telemetry.Primary;
                double phaseV = Math.Max(0, p.LineVoltageV) / Math.Sqrt(3.0);
                list.Add(new MainLineMeterViewModel
                {
                    NodeId = cfg.NodeId ?? "",
                    Index = cfg.Index,
                    Name = string.IsNullOrWhiteSpace(cfg.Name) ? (cfg.NodeId ?? $"电表{cfg.Index}") : cfg.Name!,
                    SourceBusId = cfg.SourceBusId,
                    SourceTopologyBusId = cfg.SourceTopologyBusId,
                    Direction = cfg.Direction,
                    AccuracyClass = cfg.AccuracyClass,
                    PtPrimaryVoltageV = cfg.Pt.PrimaryLineVoltageV,
                    CtPrimaryCurrentA = cfg.Ct.PrimaryCurrentA,
                    LineVoltageV = p.LineVoltageV,
                    LineCurrentA = p.LineCurrentA,
                    PhaseAngleDeg = p.PhaseAngleDeg,
                    FrequencyHz = p.FrequencyHz,
                    ActivePowerKw = p.ActivePowerKw,
                    ReactivePowerKvar = p.ReactivePowerKvar,
                    ApparentPowerKva = p.ApparentPowerKva,
                    PowerFactor = p.PowerFactor,
                    ForwardActiveEnergyKwh = meter.Telemetry.ForwardActiveEnergyKwh,
                    ReverseActiveEnergyKwh = meter.Telemetry.ReverseActiveEnergyKwh,
                    ThreePhase = new MeterThreePhaseSnapshot(
                        p.LineVoltageV, p.LineVoltageV, p.LineVoltageV,
                        p.LineCurrentA, p.LineCurrentA, p.LineCurrentA,
                        phaseV, phaseV, phaseV)
                });
            }
            return list;
        }

        /// <summary>站用母线分段/主变潮流快照；单主变兼容为一向，多主变分列时逐段给出本段电压/P/Q。</summary>
        private static List<MainLineStationSectionViewModel> ReadStationSections()
        {
            var list = new List<MainLineStationSectionViewModel>();
            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null)
                return list;
            foreach (var section in ess.ElectricalNetwork.StationSections)
            {
                var sec = section.Transformer.Secondary.Output.Ac?.Internal;
                var bus = ess.RadialGraph?.StationBusForSection(section.Index);
                var pri = section.Transformer.Primary.Output.Ac?.Internal;
                list.Add(new MainLineStationSectionViewModel
                {
                    Index = section.Index + 1,
                    Name = section.Name,
                    BusId = section.BusId,
                    TopologyBusId = section.TopologyBusId,
                    TransformerNodeId = section.TransformerNodeId,
                    BusVoltageV = bus?.LineVoltageV ?? 0,
                    PrimaryVoltageV = pri?.LineVoltageV ?? 0,
                    SecondaryVoltageV = sec?.LineVoltageV ?? 0,
                    SecondaryCurrentA = sec?.LineCurrentA ?? 0,
                    ActivePowerKw = sec?.ActivePowerKw ?? 0,
                    ReactivePowerKvar = sec?.ReactivePowerKvar ?? 0,
                    PowerFactor = sec?.PowerFactor ?? 1
                });
            }
            return list;
        }

        private static MainLineChannelViewModel BuildChannel(
            int channelIndex0, int unitIndex0, int slotInUnit0, PcsChannelSnapshot? pcs)
        {
            bool linked = IsBmsPcsLinked(channelIndex0);
            double packVoltage = GuiSimDataAccess.SafeGetDouble(
                $"ess._batteryRacks[{channelIndex0}]._currentState.TotalVoltage");
            double packCurrent = GuiSimDataAccess.SafeGetDouble(
                $"ess._batteryRacks[{channelIndex0}]._currentState.TotalCurrent");
            // 与电气端口一致：下电/断链后 DC 侧对外电压、电流为 0
            double dcVoltage = linked ? packVoltage : 0;
            double dcCurrent = linked ? packCurrent : 0;

            return new MainLineChannelViewModel
            {
                ChannelIndex = channelIndex0,
                ChannelNumber = channelIndex0 + 1,
                CompartmentNumber = channelIndex0 + 1,
                PcsNumber = channelIndex0 + 1,
                UnitIndex = unitIndex0,
                SlotInUnit = slotInUnit0,
                SocPercent = 100 * GuiSimDataAccess.SafeGetDouble(
                    $"ess._batteryRacks[{channelIndex0}]._currentState.MinClusterSOC"),
                DcVoltage = dcVoltage,
                DcCurrent = dcCurrent,
                GridConnect = GuiStatusFormatters.FormatGridConnectStatus(channelIndex0),
                BmsBlackStart = GuiStatusFormatters.FormatBmsMainLineBlackStart(channelIndex0),
                BmsCompact = BuildBmsCompact(channelIndex0, dcVoltage, dcCurrent),
                CumulativeChargeEnergyKwh = GuiSimDataAccess.SafeGetDouble(
                    $"ess._batteryRacks[{channelIndex0}]._currentState.TotalChargeEnergy"),
                CumulativeDischargeEnergyKwh = GuiSimDataAccess.SafeGetDouble(
                    $"ess._batteryRacks[{channelIndex0}]._currentState.TotalDischargeEnergy"),
                BmsEnergy = BuildBmsEnergy(channelIndex0),
                BmsRunStatus = BuildBmsRunStatus(channelIndex0),
                BmsAirConditioner = GuiStatusFormatters.FormatBmsMainLineAirConditioner(channelIndex0),
                PcsDeviceState = GuiStatusFormatters.FormatPcsMainLineDeviceState(unitIndex0, slotInUnit0, channelIndex0),
                PcsStartStop = GuiStatusFormatters.FormatPcsMainLineStartStop(unitIndex0, slotInUnit0),
                PcsTargetP = GuiStatusFormatters.FormatPcsMainLineTargetPower(unitIndex0, slotInUnit0),
                PcsActualP = GuiStatusFormatters.FormatPcsMainLineActualPower(
                    channelIndex0, pcs?.ActivePowerKw ?? 0),
                PcsTargetQ = GuiStatusFormatters.FormatPcsMainLineTargetReactive(unitIndex0, slotInUnit0),
                PcsActualQ = GuiStatusFormatters.FormatPcsMainLineActualReactive(
                    channelIndex0, pcs?.ReactivePowerKw ?? 0),
                PcsBlackStart = GuiStatusFormatters.FormatPcsMainLineBlackStart(unitIndex0, slotInUnit0, channelIndex0),
                PcsAcLine = pcs != null ? GuiStatusFormatters.FormatPcsAcLine(pcs.Value) : "—",
                PcsGridMode = pcs != null ? GuiStatusFormatters.FormatGridModeLabel(pcs.Value.GridMode) : "—",
                TargetActivePowerKw = GuiSimDataAccess.SafeGetDouble(
                    $"emu{unitIndex0 + 1}.PcsList[{slotInUnit0}].PCSActivePowerSetting"),
                TargetReactivePowerKvar = GuiSimDataAccess.SafeGetDouble(
                    $"emu{unitIndex0 + 1}.PcsList[{slotInUnit0}].PCSReactivePowerSetting"),
                ActualActivePowerKw = pcs?.ActivePowerKw
                    ?? GuiSimDataAccess.SafeGetDouble(
                        $"ess._pcsList[{channelIndex0}]._currentState.ActivePower"),
                ActualReactivePowerKvar = pcs?.ReactivePowerKw
                    ?? GuiSimDataAccess.SafeGetDouble(
                        $"ess._pcsList[{channelIndex0}]._currentState.ReactivePower"),
                EmuUnitNumber = channelIndex0 + 1,
                ActivePowerYtPoint = "yt0",
                ReactivePowerYtPoint = "yt1"
            };
        }

        private static List<MainLinePvUnitViewModel> ReadPvUnits()
        {
            int n = GuiSimDataAccess.GetPvUnitCount();
            var list = new List<MainLinePvUnitViewModel>(n);
            for (int i = 0; i < n; i++)
            {
                string id = $"pv{i + 1}";
                double onOff = GuiSimDataAccess.SafeGetDouble($"{id}.Logger.SubarrayOnOff");
                double runState = GuiSimDataAccess.SafeGetDouble($"{id}.Logger.RunState");
                double maxDischarge = GuiSimDataAccess.SafeGetDouble($"{id}.MaximumDischargePowerKw");
                var arrayA = ReadPvArray(id, "A");
                var arrayB = ReadPvArray(id, "B");
                list.Add(new MainLinePvUnitViewModel
                {
                    PvIndex = i,
                    PvNumber = i + 1,
                    DeviceId = id,
                    ActivePowerKw = GuiSimDataAccess.SafeGetDouble($"{id}.ActivePowerKw"),
                    ReactivePowerKvar = GuiSimDataAccess.SafeGetDouble($"{id}.ReactivePowerKvar"),
                    TargetActivePowerKw = GuiSimDataAccess.SafeGetDouble($"{id}.Logger.SubarrayActivePowerKw"),
                    TargetReactivePowerKvar = GuiSimDataAccess.SafeGetDouble($"{id}.Logger.SubarrayReactivePowerKvar"),
                    OnOff = onOff,
                    Running = onOff > 0.5 && runState > 0.5,
                    Standby = onOff > 0.5 && runState > 0.5
                        && Math.Abs(GuiSimDataAccess.SafeGetDouble($"{id}.Logger.SubarrayActivePowerKw")) <= 0.01
                        && Math.Abs(GuiSimDataAccess.SafeGetDouble($"{id}.ActivePowerKw")) <= 0.01,
                    GridConnectedDeviceCount = (int)GuiSimDataAccess.SafeGetDouble($"{id}.Logger.GridConnectedDeviceCount"),
                    MaximumDischargePowerKw = maxDischarge,
                    ArrayA = arrayA,
                    ArrayB = arrayB,
                    Inverters = ReadPvInverters(i + 1)
                });
            }
            return list;
        }

        /// <summary>组态 STS 支路实时快照（含受保护输出网络），按拓扑节点 Id 与主接线卡片对应。</summary>
        private static List<MainLineStsBranchViewModel> ReadStsBranches(SimulatorConfig? simCfg)
        {
            var list = new List<MainLineStsBranchViewModel>();
            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null)
                return list;
            foreach (var branch in ess.StsBranches)
            {
                var cfg = simCfg?.StsBranches?.FirstOrDefault(
                    c => string.Equals(c.Id, branch.BranchId, StringComparison.Ordinal));
                list.Add(new MainLineStsBranchViewModel
                {
                    BranchId = branch.BranchId,
                    TopologyNodeId = cfg?.TopologyNodeId ?? "",
                    SourceABusId = branch.SourceABusId,
                    SourceBBusId = branch.SourceBBusId,
                    ProtectedLoadActivePowerKw = branch.ProtectedLoadActivePowerKw,
                    ProtectedLoadReactivePowerKvar = branch.ProtectedLoadReactivePowerKvar,
                    Snapshot = branch.GetSnapshot()
                });
            }
            return list;
        }

        private static List<MainLinePvInverterViewModel> ReadPvInverters(int pv1Based)
        {
            var ess = SimulatorHost.Instance.TryGetEss();
            if (ess == null || pv1Based < 1 || pv1Based > ess.PvUnits.Count)
                return new List<MainLinePvInverterViewModel>();

            var unit = ess.PvUnits[pv1Based - 1];
            var list = new List<MainLinePvInverterViewModel>(unit.Inverters.Count);
            for (int i = 0; i < unit.Inverters.Count; i++)
            {
                var inv = unit.Inverters[i];
                var state = inv.GetCurrentState();
                bool running = inv.IsExternalRunCommand && state.Mode != OperationMode.Off;
                double setpoint = DeviceControlFacade.TryReadPvInverterActiveSetpoint(pv1Based, i, out var remembered)
                    ? remembered
                    : inv.ActivePowerSettingKw;
                bool standby = running && Math.Abs(setpoint) <= 0.01 && Math.Abs(state.ActivePower) <= 0.01;
                bool capOn = DeviceControlFacade.TryReadPvInverterMaxDischarge(pv1Based, i, out double capKw);
                // 与 Modbus yc29 / Logger yc20 同口径：先按额定封顶，再叠加单机上限。
                double available = Math.Min(inv.AvailableAcPowerKw, inv.RatedPowerKw);
                if (capOn)
                    available = Math.Min(available, capKw);
                list.Add(new MainLinePvInverterViewModel
                {
                    InverterIndex = i,
                    InverterNumber = i + 1,
                    Running = running,
                    OnOff = inv.IsExternalRunCommand ? 1 : 0,
                    Standby = standby,
                    StateText = !running ? "停机" : (standby ? "待机" : "运行"),
                    ActivePowerSettingKw = setpoint,
                    ActivePowerKw = state.ActivePower,
                    ReactivePowerSettingKvar = inv.ReactivePowerSettingKvar,
                    ReactivePowerKvar = state.ReactivePower,
                    AvailableAcPowerKw = available,
                    DischargeCapEnabled = capOn,
                    DischargeCapKw = capOn ? capKw : 0
                });
            }

            return list;
        }

        private static MainLinePvArrayViewModel ReadPvArray(string deviceId, string side)
        {
            string prefix = $"{deviceId}.Array{side}";
            return new MainLinePvArrayViewModel
            {
                Side = side,
                AmbientTemperatureC = GuiSimDataAccess.SafeGetDouble($"{prefix}.AmbientTemperatureC"),
                IncidenceAngleDeg = GuiSimDataAccess.SafeGetDouble($"{prefix}.IncidenceAngleDeg"),
                PlaneOfArrayWm2 = GuiSimDataAccess.SafeGetDouble($"{prefix}.PlaneOfArrayWm2"),
                RearWm2 = GuiSimDataAccess.SafeGetDouble($"{prefix}.RearWm2"),
                Albedo = GuiSimDataAccess.SafeGetDouble($"{prefix}.Albedo"),
                CellTemperatureC = GuiSimDataAccess.SafeGetDouble($"{prefix}.CellTemperatureC"),
                AvailableAcPowerKw = GuiSimDataAccess.SafeGetDouble($"{prefix}.AvailableAcPowerKw"),
                ActivePowerKw = GuiSimDataAccess.SafeGetDouble($"{prefix}.ActivePowerKw"),
                DcVoltageV = GuiSimDataAccess.SafeGetDouble($"{prefix}.DcVoltageV"),
                DcCurrentA = GuiSimDataAccess.SafeGetDouble($"{prefix}.DcCurrentA"),
                LimitReason = GuiSimDataAccess.SafeGetString($"{prefix}.LimitReason")
            };
        }

        private static bool IsBmsPcsLinked(int bmsIndex0) =>
            GuiSimDataAccess.SafeGetBool($"bms{bmsIndex0 + 1}.BatteryStacks[0].IsPcsLinked")
            || GuiSimDataAccess.SafeGetBool(
                $"ess._batteryRacks[{bmsIndex0}]._currentState.IsPcsLinked");

        private static string BuildBmsCompact(int bmsIndex0, double dcVoltage, double dcCurrent)
        {
            double s = 100 * GuiSimDataAccess.SafeGetDouble(
                $"ess._batteryRacks[{bmsIndex0}]._currentState.MinClusterSOC");
            return $"SOC {s:0.0}%  Vdc {dcVoltage:0.0}  Idc {dcCurrent:0.0}";
        }

        private static string BuildBmsEnergy(int bmsIndex0)
        {
            double ch = GuiSimDataAccess.SafeGetDouble(
                $"ess._batteryRacks[{bmsIndex0}]._currentState.TotalChargeEnergy");
            double dis = GuiSimDataAccess.SafeGetDouble(
                $"ess._batteryRacks[{bmsIndex0}]._currentState.TotalDischargeEnergy");
            return $"累计充 {ch:0.0} / 放 {dis:0.0} kWh";
        }

        private static string BuildBmsRunStatus(int bmsIndex0)
        {
            int code = (int)GuiSimDataAccess.SafeGetDouble(
                $"bms{bmsIndex0 + 1}.BatteryStacks[0].OperationStatus");
            string label = BmsMapper.GetStackOperationStatusLabel(code);
            return $"运行:{label}";
        }

        private static string FormatBreaker(bool closed, bool tripped) =>
            tripped ? "跳闸" : closed ? "合" : "分";
    }

    public sealed class MainLineViewModel
    {
        public bool PropagationEnabled { get; set; }
        public bool MainBreakerClosed { get; set; }
        public bool MainBreakerTripped { get; set; }
        public string MainBreakerLabel { get; set; } = "";
        public double PccLineVoltageV { get; set; }
        public double StationBus35LineVoltageV { get; set; }
        public BusNodeSnapshot? BusGrid { get; set; }
        public BusNodeSnapshot? Bus35Propagation { get; set; }
        public AcPhasorSnapshot MeterPrimary { get; set; }
        public AcPhasorSnapshot MainTransformerPrimary { get; set; }
        public AcPhasorSnapshot MainTransformerSecondary { get; set; }
        public double LoadActivePowerKw { get; set; }
        public double LoadReactivePowerKvar { get; set; }
        public double LoadActivePowerSetKw { get; set; }
        public double LoadReactivePowerSetKvar { get; set; }
        public bool SvgPresent { get; set; }
        public int SvgRunState { get; set; }
        public int SvgRunCommand { get; set; }
        public double SvgReactivePowerKvar { get; set; }
        public double SvgReactiveSetpointKvar { get; set; }
        public double SvgAvailableReactiveUpperKvar { get; set; }
        public double SvgRatedCapacityKvar { get; set; }
        public double GridNominalLineVoltageV { get; set; }
        public double GridNominalFrequencyHz { get; set; }
        public double SystemFrequencyHz { get; set; }
        public MeterThreePhaseSnapshot MeterThreePhase { get; set; }
        public string BlackStartSummary { get; set; } = "";
        public List<MainLineUnitViewModel> Units { get; set; } = new();
        /// <summary>组态三相电表逐表实时数据（按 simMeter 序号）。</summary>
        public List<MainLineMeterViewModel> Meters { get; set; } = new();
        /// <summary>站用母线分段（主变→35 kV 母线）潮流快照，多主变分列时逐段独立。</summary>
        public List<MainLineStationSectionViewModel> StationSections { get; set; } = new();
        public List<MainLinePvUnitViewModel> PvUnits { get; set; } = new();
        /// <summary>单台并网柴发快照；工程未配置时为 null。</summary>
        public DieselGeneratorSnapshot? DieselGenerator { get; set; }
        /// <summary>组态 STS 支路实时快照（含受保护输出网络）；未配置时为空。</summary>
        public List<MainLineStsBranchViewModel> StsBranches { get; set; } = new();
        /// <summary>未绑定储能单元的三相断路器协议合闸。键为组态节点 id。</summary>
        public Dictionary<string, bool> MvBreakerClosed { get; set; } = new();

        /// <summary>工程模式开启且存在激活组态时为 true，前端按组态拓扑绘制主接线。</summary>
        public bool EngineeringMode { get; set; }
        /// <summary>工程模式组态中是否存在「负载」节点；无则概览负载置灰冻结。</summary>
        public bool HasTopologyLoad { get; set; }
        /// <summary>激活工程的组态草稿是否比当前仿真运行态快照更新（保存后尚未应用并重启）。</summary>
        public bool TopologyHasPendingChanges { get; set; }
        public DateTime? TopologyDraftUpdatedAtUtc { get; set; }
        public DateTime? TopologyRuntimeUpdatedAtUtc { get; set; }
        public string? ActiveProjectName { get; set; }
        public TopologyProject? Topology { get; set; }
        public List<TopologyTemplate>? TopologyTemplates { get; set; }
    }

    public sealed class MainLineStsBranchViewModel
    {
        public string BranchId { get; set; } = "";
        /// <summary>来源组态 STS 节点 Id；用于主接线卡片与运行时支路对应。</summary>
        public string TopologyNodeId { get; set; } = "";
        public string SourceABusId { get; set; } = "";
        public string SourceBBusId { get; set; } = "";
        public double ProtectedLoadActivePowerKw { get; set; }
        public double ProtectedLoadReactivePowerKvar { get; set; }
        /// <summary>STS 子系统快照：设备状态、A/B 分区潮流与受保护输出网络。</summary>
        public EssSimulator.EssDeviceSimModel.Sts.StsSubsystemSnapshot? Snapshot { get; set; }
    }

    public sealed class MainLineUnitViewModel
    {
        public int UnitIndex { get; set; }
        public int UnitNumber { get; set; }
        /// <summary>组态/配置是否绑定单元断路器；false 时前端不再显示合成单元断路器。</summary>
        public bool HasUnitBreaker { get; set; } = true;
        /// <summary>组态/配置是否绑定单元电表；false 时前端不再显示合成单元电表。</summary>
        public bool HasUnitMeter { get; set; } = true;
        public bool UnitBreakerClosed { get; set; }
        public bool UnitBreakerTripped { get; set; }
        public string UnitBreakerLabel { get; set; } = "";
        public AcPhasorSnapshot UnitTransformerPrimary { get; set; }
        public AcPhasorSnapshot UnitTransformerSecondary { get; set; }
        public string UnitTransformerLine { get; set; } = "";
        public BusNodeSnapshot? Bus690 { get; set; }
        /// <summary>单元内各槽位 PCS 电气快照（可含 null，与布局台数对齐）。</summary>
        public IReadOnlyList<PcsChannelSnapshot?> PcsChannels { get; set; } = Array.Empty<PcsChannelSnapshot?>();
        /// <summary>单元内各槽位运行时通道（实时数据 + 控制），按槽位顺序。</summary>
        public List<MainLineChannelViewModel> Channels { get; set; } = new();
        public MeterThreePhaseSnapshot UnitMeterThreePhase { get; set; }
        public double UnitMeterActivePowerKw { get; set; }
        public double UnitMeterReactivePowerKvar { get; set; }
        public double UnitMeterPowerFactor { get; set; }
        public double UnitMeterFrequencyHz { get; set; }
        public double UnitTransformerLoadFraction { get; set; }
        public double UnitTransformerOilTemperatureC { get; set; }
        public double UnitTransformerActivePowerKw { get; set; }
        public double UnitTransformerReactivePowerKvar { get; set; }
    }

    public sealed class MainLineMeterViewModel
    {
        public string NodeId { get; set; } = "";
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string? SourceBusId { get; set; }
        public string? SourceTopologyBusId { get; set; }
        public MeterDirection Direction { get; set; }
        public string AccuracyClass { get; set; } = "";
        public double PtPrimaryVoltageV { get; set; }
        public double CtPrimaryCurrentA { get; set; }
        public double LineVoltageV { get; set; }
        public double LineCurrentA { get; set; }
        public double PhaseAngleDeg { get; set; }
        public double FrequencyHz { get; set; }
        public double ActivePowerKw { get; set; }
        public double ReactivePowerKvar { get; set; }
        public double ApparentPowerKva { get; set; }
        public double PowerFactor { get; set; }
        public double ForwardActiveEnergyKwh { get; set; }
        public double ReverseActiveEnergyKwh { get; set; }
        public MeterThreePhaseSnapshot ThreePhase { get; set; }
    }

    public sealed class MainLineStationSectionViewModel
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string BusId { get; set; } = "";
        public string TopologyBusId { get; set; } = "";
        public string TransformerNodeId { get; set; } = "";
        public double BusVoltageV { get; set; }
        public double PrimaryVoltageV { get; set; }
        public double SecondaryVoltageV { get; set; }
        public double SecondaryCurrentA { get; set; }
        public double ActivePowerKw { get; set; }
        public double ReactivePowerKvar { get; set; }
        public double PowerFactor { get; set; } = 1;
    }

    public sealed class MainLineChannelViewModel
    {
        public int ChannelIndex { get; set; }
        public int ChannelNumber { get; set; }
        public int CompartmentNumber { get; set; }
        public int PcsNumber { get; set; }
        public int UnitIndex { get; set; }
        public int SlotInUnit { get; set; }
        public double SocPercent { get; set; }
        public double DcVoltage { get; set; }
        public double DcCurrent { get; set; }
        public string GridConnect { get; set; } = "";
        public string BmsBlackStart { get; set; } = "";
        public string BmsCompact { get; set; } = "";
        public double CumulativeChargeEnergyKwh { get; set; }
        public double CumulativeDischargeEnergyKwh { get; set; }
        public string BmsEnergy { get; set; } = "";
        public string BmsRunStatus { get; set; } = "";
                /// <summary>BMS 舱空调状态与柜内温度（如「空调:制冷 25.3℃ 设20.0℃」）。</summary>
                public string BmsAirConditioner { get; set; } = "";
        public string PcsDeviceState { get; set; } = "";
        public string PcsStartStop { get; set; } = "";
        public string PcsTargetP { get; set; } = "";
        public string PcsActualP { get; set; } = "";
        public string PcsTargetQ { get; set; } = "";
        public string PcsActualQ { get; set; } = "";
        public string PcsBlackStart { get; set; } = "";
        public string PcsAcLine { get; set; } = "";
        public string PcsGridMode { get; set; } = "";
        public double TargetActivePowerKw { get; set; }
        public double TargetReactivePowerKvar { get; set; }
        /// <summary>PCS 实时有功 kW：&gt;0 放电，&lt;0 充电。</summary>
        public double ActualActivePowerKw { get; set; }
        public double ActualReactivePowerKvar { get; set; }
        /// <summary>对应 simEmu 编号（与全局 PCS 编号 1:1）。</summary>
        public int EmuUnitNumber { get; set; }
        public string ActivePowerYtPoint { get; set; } = "yt0";
        public string ReactivePowerYtPoint { get; set; } = "yt1";
    }

    public sealed class MainLinePvUnitViewModel
    {
        public int PvIndex { get; set; }
        public int PvNumber { get; set; }
        public string DeviceId { get; set; } = "";
        public double ActivePowerKw { get; set; }
        public double ReactivePowerKvar { get; set; }
        public double TargetActivePowerKw { get; set; }
        public double TargetReactivePowerKvar { get; set; }
        public double OnOff { get; set; }
        public bool Running { get; set; }
        public bool Standby { get; set; }
        public int GridConnectedDeviceCount { get; set; }
        public double MaximumDischargePowerKw { get; set; }
        public List<MainLinePvInverterViewModel> Inverters { get; set; } = new();
        public MainLinePvArrayViewModel ArrayA { get; set; } = new();
        public MainLinePvArrayViewModel ArrayB { get; set; } = new();
    }

    public sealed class MainLinePvInverterViewModel
    {
        public int InverterIndex { get; set; }
        public int InverterNumber { get; set; }
        public bool Running { get; set; }
        public bool Standby { get; set; }
        public double OnOff { get; set; }
        public string StateText { get; set; } = "停机";
        public double ActivePowerSettingKw { get; set; }
        public double ActivePowerKw { get; set; }
        public double ReactivePowerSettingKvar { get; set; }
        public double ReactivePowerKvar { get; set; }
        public double AvailableAcPowerKw { get; set; }
        public bool DischargeCapEnabled { get; set; }
        public double DischargeCapKw { get; set; }
    }

    public sealed class MainLinePvArrayViewModel
    {
        public string Side { get; set; } = "A";
        public double AmbientTemperatureC { get; set; } = 25;
        public double IncidenceAngleDeg { get; set; } = 90;
        public double PlaneOfArrayWm2 { get; set; }
        public double RearWm2 { get; set; }
        public double Albedo { get; set; }
        public double CellTemperatureC { get; set; } = 25;
        public double AvailableAcPowerKw { get; set; }
        public double ActivePowerKw { get; set; }
        public double DcVoltageV { get; set; }
        public double DcCurrentA { get; set; }
        public string LimitReason { get; set; } = "";
    }
}
