using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Web.Topology
{
    /// <summary>
    /// 将组态工程映射为径向电站运行时配置（规模 + 参数 + 电表抽头）。
    /// 母线/电表连线解析为运行时母线 Id，供电表按实际挂点采样；
    /// 储能单元数 = 含 PCS 的 EMU 虚拟节点数，每单元 PCS 数 = 通过 emuId 归入该 EMU 的 PCS 节点数；
    /// 光伏单元（旧 pv_unit，或 pvu 下的光伏 PCS + 方阵）展开为 overlay.PvUnits，运行时挂在 35 kV 母线送电。
    /// 工程中的 SVG 节点启用站用 SVG，并带上额定容量。
    /// 工程须至少包含一个含 PCS 的 EMU 或光伏单元。
    /// </summary>
    public static class TopologyRuntimeConverter
    {
        /// <summary>
        /// 应用到仿真前：先走保存级校验（电网/主断路器/并网点电表），再生成 overlay。
        /// </summary>
        public static (TopologyRuntimeOverlay? Overlay, TopologyValidationResult Validation) ConvertForApply(TopologyProject project)
        {
            var save = TopologyValidator.ValidateProjectForSave(project);
            if (!save.Ok)
                return (null, save);
            return Convert(project);
        }

        public static (TopologyRuntimeOverlay? Overlay, TopologyValidationResult Validation) Convert(TopologyProject project)
        {
            if (project == null)
                return (null, Fail("PROJECT_NULL", "工程为空"));

            TopologyValidator.RefreshAcBusEnergization(project);
            var stsAssets = TopologyStsOutputAssets.Collect(project);

            var emus = project.Nodes.Where(n => n.TemplateId == "emu").OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
            // 运行时 PCS/BMS 全局编号必须跟随组态画布里 PCS 设备的 (Y,X,Id) 顺序（主接线图
            // 排布也按该顺序），不能用 EMU 虚拟节点的位置：EMU 只是分组归属，画布位置可能远
            // 离它名下的 PCS，按其排序会让 "PCS-02" 的卡片绑到另一台 PCS 的遥测/控制通道。
            var pcsNodes = project.Nodes.Where(n => n.TemplateId == "pcs" && !stsAssets.PcsIds.Contains(n.Id))
                .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
            var pcsCanvasRank = pcsNodes
                .Select((node, index) => (node.Id, index))
                .ToDictionary(x => x.Id, x => x.index, StringComparer.Ordinal);
            var pvUnits = project.Nodes.Where(n => n.TemplateId == "pv_unit" && !stsAssets.PvUnitIds.Contains(n.Id))
                .OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
            var pvBranches = TopologyValidator.ListPvBranches(project, stsAssets.PvPcsIds)
                .Where(g => !stsAssets.PvGroupIds.Contains(g.Unit.Id))
                .ToList();
            var emusWithPcs = emus
                .Select(e => (Emu: e, Pcs: pcsNodes.Where(p => TopologyParamHelper.GetString(p.Parameters, "emuId") == e.Id).ToList()))
                .Where(g => g.Pcs.Count > 0)
                .OrderBy(g => pcsCanvasRank[g.Pcs[0].Id])
                .ToList();
            var branchDetails = new List<string>();
            var branchCheck = TopologyValidator.ValidatePvBranches(project, branchDetails, stsAssets.PvPcsIds);
            if (branchCheck != null)
                return (null, branchCheck);
            if (emusWithPcs.Count == 0 && pvUnits.Count == 0 && pvBranches.Count == 0 && !stsAssets.HasAny)
                return (null, Fail("NO_GENERATION_UNIT", "工程中至少需要一个站级或 STS 受保护输出侧的发电/用电资产"));

            var dieselNodes = project.Nodes
                .Where(n => n.TemplateId == TopologyTemplates.DieselGeneratorId)
                .ToList();
            if (dieselNodes.Count > 1)
                return (null, Fail("DIESEL_DUPLICATE", "首版只支持一台柴发机组"));
            var dieselCheck = TopologyValidator.ValidateDieselGeneratorNodes(project);
            if (dieselCheck != null)
                return (null, dieselCheck);

            var svgCheck = TopologyValidator.ValidateSvgNodes(project);
            if (svgCheck != null)
                return (null, svgCheck);

            var stsCheck = TopologyValidator.ValidateStsNodes(project);
            if (stsCheck != null)
                return (null, stsCheck);

            foreach (var pv in pvUnits)
            {
                var model = TopologyParamHelper.GetString(pv.Parameters, "moduleModel");
                if (string.IsNullOrWhiteSpace(model))
                    continue;
                if (!EssDeviceSimModel.Pv.TrinaPvModuleCatalog.TryGet(model, out _))
                {
                    var known = string.Join("、", EssDeviceSimModel.Pv.TrinaPvModuleCatalog.KnownModels);
                    return (null, Fail("PV_UNKNOWN_MODULE", $"未知光伏组件型号。已知型号：{known}"));
                }
            }

            var overlay = new TopologyRuntimeOverlay
            {
                SourceProjectId = project.Id,
                SourceProjectName = project.Name,
                GeneratedAtUtc = DateTime.UtcNow,
                MvBreakers = MvBreakerProtocolLayout.Enumerate(project)
            };
            if (dieselNodes.Count == 1)
            {
                try
                {
                    overlay.DieselGenerator = BuildDieselGeneratorConfig(project, dieselNodes[0]);
                    _ = new EssSimulator.EssDeviceSimModel.Devices.DieselGeneratorDevice("dg1", overlay.DieselGenerator);
                }
                catch (ArgumentException ex)
                {
                    return (null, Fail("DIESEL_CONFIG_INVALID", $"柴发参数无效：{ex.Message}"));
                }
                overlay.Notes.Add(
                    $"{overlay.DieselGenerator.Name} → 35 kV 母线（{overlay.DieselGenerator.RatedPowerKw:0.#} kW，并网 PQ{(overlay.DieselGenerator.EnableIslandMode ? "，可失电转孤岛" : "，孤岛未启用")}）");
            }

            var stsNodes = TopologyValidator.OrderedStsNodes(project);
            for (int i = 0; i < stsNodes.Count; i++)
            {
                var cfg = BuildStsBranchConfig(project, stsNodes[i], i + 1);
                overlay.StsBranches.Add(cfg);
                overlay.Notes.Add(
                    $"{cfg.Device.Name}（{cfg.Id}）→ {cfg.Device.VoltageProfileId} · A={cfg.SourceABusId} / B={cfg.SourceBBusId} · 受保护负载 {cfg.ProtectedLoadActivePowerKw:0.##} kW");
                if (cfg.OutputNetwork != null)
                {
                    overlay.HasStsProtectedOutputNetworks = true;
                    overlay.Notes.Add(
                        $"{cfg.Device.Name} 受保护输出网络：负载 {cfg.OutputNetwork.Loads.Count} / 光伏 {cfg.OutputNetwork.PvUnits.Count} / 储能 {cfg.OutputNetwork.Storages.Count}（{cfg.OutputNetwork.Name}）");
                }
            }
            if (overlay.HasStsProtectedOutputNetworks)
                overlay.HasStationGeneration = overlay.EssUnits.Count > 0 || overlay.PvUnits.Count > 0 || pvBranches.Count > 0;

            var grid = project.Nodes.FirstOrDefault(n => n.TemplateId == "grid");
            if (grid != null)
            {
                overlay.Pcc = new PccConfig
                {
                    NominalLineVoltage = TopologyParamHelper.GetDouble(grid.Parameters, "outputVoltage", 220000),
                    ShortCircuitMva = TopologyParamHelper.GetDouble(grid.Parameters, "shortCircuitMva", 750),
                    StationBusNominalLineVoltage = 35000
                };
                overlay.Notes.Add($"电网 → Pcc {overlay.Pcc.NominalLineVoltage / 1000:0.#} kV");
            }

            var electricalMapping = TopologyElectricalMapper.Map(project);
            var stationXfmrs = TopologyElectricalMapper.OrderedStationTransformers(project);
            var stationSections = new List<StationSectionRuntimeConfig>();
            for (int i = 0; i < stationXfmrs.Count; i++)
            {
                var xfmrNode = stationXfmrs[i];
                var topologyBus = project.Nodes
                    .Where(n => n.TemplateId == "ac_bus")
                    .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id, StringComparer.Ordinal)
                    .FirstOrDefault(n => electricalMapping.BusSectionIndices.TryGetValue(n.Id, out int section)
                        && section == i);
                stationSections.Add(new StationSectionRuntimeConfig
                {
                    Index = i,
                    Name = NodeDisplayName(xfmrNode) ?? $"主变{i + 1}",
                    TransformerNodeId = xfmrNode.Id,
                    TopologyBusId = topologyBus?.Id ?? "",
                    BusId = RuntimeBusIds.StationSection(i),
                    Transformer = BuildStationTransformerConfig(xfmrNode)
                });
            }
            overlay.StationSections = stationSections;

            if (stationSections.Count > 0)
            {
                var firstSection = stationSections[0];
                overlay.Transformer = firstSection.Transformer;
                if (overlay.Pcc != null)
                    overlay.Pcc.StationBusNominalLineVoltage = overlay.Transformer.SecondaryVoltage;
                if (stationSections.Count == 1)
                {
                    overlay.Notes.Add($"主变 → {overlay.Transformer.PrimaryVoltage / 1000:0.#}/{overlay.Transformer.SecondaryVoltage / 1000:0.#} kV");
                }
                else
                {
                    overlay.Notes.Add($"主变 → {overlay.Transformer.PrimaryVoltage / 1000:0.#}/{overlay.Transformer.SecondaryVoltage / 1000:0.#} kV（{stationSections.Count} 台分列运行）");
                    foreach (var section in stationSections)
                    {
                        overlay.Notes.Add(
                            $"35 kV 第 {section.Index + 1} 段 → {section.BusId} · {section.Name}"
                            + $"（{section.Transformer.PrimaryVoltage / 1000:0.#}/{section.Transformer.SecondaryVoltage / 1000:0.#} kV）");
                    }
                }
            }
            else
            {
                double stationV = overlay.Pcc?.NominalLineVoltage ?? 35000;
                overlay.Transformer = new TransformerConfig
                {
                    Present = false,
                    PrimaryVoltage = stationV,
                    SecondaryVoltage = stationV
                };
                if (overlay.Pcc != null)
                    overlay.Pcc.StationBusNominalLineVoltage = stationV;
                overlay.Notes.Add("组态无站用主变：主断下游直接接到站用母线");
            }

            // 三相电表一律是只读测量设备：全部进入运行时，各自采样所接运行时母线、各自生成从站；
            // 不再读取 isPccMeter / emuId / groupId 等绑定字段。
            // 并网点摘要（PccMeter / simEm）只按接线位置自动推导，不暴露为用户配置。
            const double PtSecondaryV = 100;
            const double CtSecondaryA = 5;
            var meterConfigs = new List<MeterInstanceConfig>();
            int meterIndex = 0;
            var orderedMeters = project.Nodes
                .Where(n => n.TemplateId == "ac_meter")
                .OrderBy(n => n.Y).ThenBy(n => n.X).ThenBy(n => n.Id, StringComparer.Ordinal)
                .ToList();
            foreach (var meterNode in orderedMeters)
            {
                string? sourceBusId = TopologyElectricalMapper.ResolveMeterSourceBusId(project, meterNode);
                string meterLabel = NodeDisplayName(meterNode) ?? meterNode.Id;
                var connectedBus = TopologyElectricalMapper.FindConnectedAcBus(project, meterNode.Id);
                if (string.IsNullOrWhiteSpace(sourceBusId))
                {
                    overlay.Notes.Add($"电表「{meterLabel}」未接入可解析的 AC 母线，未生成运行时电表/从站");
                    continue;
                }

                meterIndex++;
                double ptPri = TopologyParamHelper.GetDouble(meterNode.Parameters, "ptPrimaryVoltage", 220000);
                double ctPri = TopologyParamHelper.GetDouble(meterNode.Parameters, "ctPrimaryCurrent", 2000);
                var direction = ParseMeterDirection(meterNode);
                var cfg = new MeterInstanceConfig
                {
                    NodeId = meterNode.Id,
                    Index = meterIndex,
                    Name = meterLabel,
                    MountDescription = connectedBus == null
                        ? $"组态电表「{meterLabel}」→ {sourceBusId}"
                        : $"组态电表「{meterLabel}」接「{connectedBus.Label}」→ {sourceBusId}",
                    ReportedQuantity = MeterReportedQuantity.Primary,
                    Direction = direction,
                    AccuracyClass = TopologyParamHelper.GetString(meterNode.Parameters, "accuracyClass", "0.2S"),
                    SourceBusId = sourceBusId,
                    SourceTopologyBusId = connectedBus?.Id,
                    Pt = new PtConfig
                    {
                        PrimaryLineVoltageV = ptPri,
                        SecondaryLineVoltageV = PtSecondaryV,
                        Connection = ThreePhaseConnection.Star
                    },
                    Ct = new CtConfig
                    {
                        PrimaryCurrentA = ctPri,
                        SecondaryCurrentA = CtSecondaryA
                    }
                };
                meterConfigs.Add(cfg);
                overlay.Notes.Add($"电表「{meterLabel}」→ {sourceBusId} · {ptPri / 1000:0.#} kV / {ctPri:0.#} A（二次固定 {PtSecondaryV:0}V / {CtSecondaryA:0}A）"
                    + $" · 方向 {(direction == MeterDirection.Reverse ? "反向" : "正向")}");
            }

            overlay.Meter = new MeterConfig
            {
                Meters = meterConfigs
            };
            var autoPcc = meterConfigs.FirstOrDefault(m =>
                    string.Equals(m.SourceBusId, RuntimeBusIds.AfterMainBreaker, StringComparison.Ordinal))
                ?? meterConfigs.FirstOrDefault(m =>
                    string.Equals(m.SourceBusId, RuntimeBusIds.Grid, StringComparison.Ordinal));
            if (autoPcc != null)
            {
                // 深拷贝，PccMeter 与 Meters 中的独立表计互不共享可变配置。
                overlay.Meter.PccMeter = CloneMeterInstance(autoPcc);
                overlay.Notes.Add($"系统并网点表自动取「{autoPcc.Name}」（{autoPcc.SourceBusId}），用于主接线摘要与旧 simEm");
            }

            // 单元变取首个 EMU 参数；若该 EMU 有双耳箱变则用其电压/容量
            var firstPcs = emusWithPcs.SelectMany(g => g.Pcs).FirstOrDefault();
            if (emusWithPcs.Count > 0)
            {
                var emuSource = emusWithPcs[0].Emu;
                var pcsSource = firstPcs!;
                var firstSplit = project.Nodes
                    .Where(n =>
                        TopologyTemplates.IsSplitTransformer(n.TemplateId) &&
                        TopologyParamHelper.GetString(n.Parameters, "emuId") == emuSource.Id)
                    .OrderBy(n => n.Y).ThenBy(n => n.X)
                    .FirstOrDefault();
                // 非双耳单元变：优先使用组态中绑定到该 EMU 的变压器节点，
                // 保证图上容量/变比/损耗与运行时模型是同一份参数。
                var unitXfNode = project.Nodes
                    .Where(n =>
                        string.Equals(n.TemplateId, "transformer", StringComparison.OrdinalIgnoreCase) &&
                        TopologyParamHelper.GetString(n.Parameters, "emuId") == emuSource.Id)
                    .OrderBy(n => n.Y).ThenBy(n => n.X)
                    .FirstOrDefault();
                var unitXfParams = unitXfNode?.Parameters ?? new Dictionary<string, object?>();
                overlay.UnitTransformer = firstSplit != null
                    ? new UnitTransformerConfig
                    {
                        PrimaryVoltage = TopologyParamHelper.GetDouble(firstSplit.Parameters, "primaryVoltage", 35000),
                        SecondaryVoltage = TopologyParamHelper.GetDouble(firstSplit.Parameters, "secondaryVoltage", 690),
                        RatedPower = TopologyParamHelper.GetDouble(firstSplit.Parameters, "ratedPowerKva", 6300),
                        ImpedancePercent = TopologyParamHelper.GetDouble(firstSplit.Parameters, "impedancePercent", 6),
                        NoLoadLoss = TopologyParamHelper.GetDouble(firstSplit.Parameters, "noLoadLossW", 80),
                        LoadLoss = TopologyParamHelper.GetDouble(firstSplit.Parameters, "loadLossW", 400)
                    }
                    : new UnitTransformerConfig
                    {
                        PrimaryVoltage = TopologyParamHelper.GetDouble(unitXfParams, "primaryVoltage",
                            TopologyParamHelper.GetDouble(emuSource.Parameters, "unitXfPrimaryV", 35000)),
                        SecondaryVoltage = TopologyParamHelper.GetDouble(unitXfParams, "secondaryVoltage",
                            TopologyParamHelper.GetDouble(emuSource.Parameters, "unitXfSecondaryV", 690)),
                        RatedPower = TopologyParamHelper.GetDouble(unitXfParams, "ratedPowerKva",
                            TopologyParamHelper.GetDouble(emuSource.Parameters, "unitXfRatedKva", 6300)),
                        ImpedancePercent = TopologyParamHelper.GetDouble(unitXfParams, "impedancePercent", 4),
                        NoLoadLoss = TopologyParamHelper.GetDouble(unitXfParams, "noLoadLossW", 100),
                        LoadLoss = TopologyParamHelper.GetDouble(unitXfParams, "loadLossW", 200)
                    };
                double acNominal = overlay.UnitTransformer.SecondaryVoltage;
                double pcsMaxKw = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsMaxPowerKw", 1250);
                double maxCurrent = TopologyParamHelper.GetDouble(pcsSource.Parameters, "maxCurrent", 0);
                if (maxCurrent <= 0)
                {
                    // 未配置时按最大功率与交流额定电压估算，并留 10% 裕量。
                    maxCurrent = pcsMaxKw * 1000 / (Math.Sqrt(3) * Math.Max(acNominal, 1)) * 1.1;
                }
                overlay.Pcs = new PcsPhysicalConfig
                {
                    RatedPower = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsRatedPowerKw", 1250),
                    MaxPower = pcsMaxKw,
                    Efficiency = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsEfficiency", 0.99),
                    DcVoltageRangeMin = TopologyParamHelper.GetDouble(pcsSource.Parameters, "dcVoltageMin", 1000),
                    DcVoltageRangeMax = TopologyParamHelper.GetDouble(pcsSource.Parameters, "dcVoltageMax", 1500),
                    AcVoltageRangeMin = TopologyParamHelper.GetDouble(pcsSource.Parameters, "acVoltageMin", 0),
                    AcVoltageRangeMax = TopologyParamHelper.GetDouble(pcsSource.Parameters, "acVoltageMax", 0),
                    MaxCurrent = maxCurrent,
                    AcVoltageNominal = acNominal
                };
            }
            else if (pvBranches.Count > 0)
            {
                var pcsSource = pvBranches[0].Branches[0];
                var pvXf = TopologyValidator.TransformersOfPvu(project, pvBranches[0].Unit.Id).FirstOrDefault();
                var xp = pvXf?.Parameters ?? new Dictionary<string, object?>();
                overlay.UnitTransformer = new UnitTransformerConfig
                {
                    PrimaryVoltage = TopologyParamHelper.GetDouble(xp, "primaryVoltage", 35000),
                    SecondaryVoltage = TopologyParamHelper.GetDouble(xp, "secondaryVoltage", 690),
                    RatedPower = TopologyParamHelper.GetDouble(xp, "ratedPowerKva", 1280)
                };
                overlay.Pcs = new PcsPhysicalConfig
                {
                    RatedPower = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsRatedPowerKw", 320),
                    MaxPower = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsMaxPowerKw", 352),
                    Efficiency = TopologyParamHelper.GetDouble(pcsSource.Parameters, "pcsEfficiency", 0.99),
                    DcVoltageRangeMin = TopologyParamHelper.GetDouble(pcsSource.Parameters, "dcVoltageMin", 500),
                    DcVoltageRangeMax = TopologyParamHelper.GetDouble(pcsSource.Parameters, "dcVoltageMax", 1500),
                    AcVoltageNominal = overlay.UnitTransformer.SecondaryVoltage
                };
            }
            else if (pvUnits.Count > 0)
            {
                var pvSource = pvUnits[0];
                overlay.UnitTransformer = new UnitTransformerConfig
                {
                    PrimaryVoltage = TopologyParamHelper.GetDouble(pvSource.Parameters, "unitXfPrimaryV", 35000),
                    SecondaryVoltage = TopologyParamHelper.GetDouble(pvSource.Parameters, "unitXfSecondaryV", 690),
                    RatedPower = TopologyParamHelper.GetDouble(pvSource.Parameters, "unitXfRatedKva", 1280)
                };
                overlay.Pcs = new PcsPhysicalConfig
                {
                    RatedPower = TopologyParamHelper.GetDouble(pvSource.Parameters, "inverterRatedPowerKw", 320),
                    MaxPower = TopologyParamHelper.GetDouble(pvSource.Parameters, "inverterMaxPowerKw", 352),
                    Efficiency = TopologyParamHelper.GetDouble(pvSource.Parameters, "inverterEfficiency", 0.99),
                    DcVoltageRangeMin = TopologyParamHelper.GetDouble(pvSource.Parameters, "dcVoltageMin", 500),
                    DcVoltageRangeMax = TopologyParamHelper.GetDouble(pvSource.Parameters, "dcVoltageMax", 1500),
                    AcVoltageNominal = TopologyParamHelper.GetDouble(pvSource.Parameters, "unitXfSecondaryV", 690)
                };
            }

            // 负载：绑定电站概览；有功仅允许消耗（≤0），缺省节点或未填时初始化为 0/0
            // 由 STS 输出端口直接供电的 load 是受保护负载，不并入站用基础负荷，避免重复计量。
            var stsOwnedLoadIds = TopologyStsConnections.FindLoadNodeIds(project);
            var loadNode = project.Nodes.FirstOrDefault(n => n.TemplateId == "load" && !stsOwnedLoadIds.Contains(n.Id));
            double loadP = loadNode == null
                ? 0
                : TopologyParamHelper.GetDouble(loadNode.Parameters, "activePowerKw", 0);
            double loadQ = loadNode == null
                ? 0
                : TopologyParamHelper.GetDouble(loadNode.Parameters, "reactivePowerKvar", 0);
            if (loadP > 0) loadP = 0; // 禁止向电网释放有功
            string loadSourceBusId = loadNode == null
                ? ""
                : TopologyElectricalMapper.ResolveNodeConnectedRuntimeBusId(project, electricalMapping, loadNode) ?? "";
            overlay.Load = new LoadConfig
            {
                ActivePowerPlan = loadP,
                ReactivePowerPlan = loadQ,
                // 多段组态按实际连接的 220 kV/35 kV 母线归集；单段保持旧行为（挂第一段 35 kV）。
                SourceBusId = stationSections.Count > 1 ? loadSourceBusId : ""
            };
            overlay.Notes.Add(loadNode == null
                ? "负载：组态无负载节点，初始化 P/Q = 0 / 0"
                : $"负载「{loadNode.Label}」→ 概览绑定 · P {loadP:0.##} kW · Q {loadQ:0.##} kvar（有功仅消耗）");

            var svgNode = project.Nodes.FirstOrDefault(n => n.TemplateId == "svg");
            if (svgNode != null)
            {
                overlay.EnableSvg = true;
                overlay.SvgRatedCapacityKvar = TopologyParamHelper.GetDouble(
                    svgNode.Parameters, "ratedCapacityKvar", 10000);
                overlay.Notes.Add($"SVG「{svgNode.Label}」→ {overlay.SvgRatedCapacityKvar:0.#} kvar");
            }

            var pvCount = pvBranches.Count + pvUnits.Count;
            int pvIndex = 0;
            foreach (var group in pvBranches)
            {
                pvIndex++;
                var unit = ToPvBranchUnit(project, group, pvIndex);
                unit.StationSectionIndex = TopologyElectricalMapper.ResolveStationSection(
                    project, electricalMapping,
                    new[] { group.Unit.Id }.Concat(group.Branches.Select(b => b.Id)));
                overlay.PvUnits.Add(unit);
                overlay.Notes.Add($"{unit.Name}: 光伏PCS×{unit.InverterCount}（{unit.InverterRatedPowerKw:0.#} kW）");
            }
            foreach (var node in pvUnits)
            {
                pvIndex++;
                var unit = ToPvUnit(node, pvIndex);
                unit.StationSectionIndex = TopologyElectricalMapper.ResolveStationSection(
                    project, electricalMapping, new[] { node.Id });
                overlay.PvUnits.Add(unit);
                overlay.Notes.Add($"{unit.Name}: 逆变器×{unit.InverterCount}（{unit.InverterRatedPowerKw:0.#} kW）");
            }
            if (pvCount > 0)
                overlay.Notes.Add($"光伏单元×{pvCount}：已展开运行时配置");

            int unitIndex = 0;
            foreach (var group in emusWithPcs)
            {
                unitIndex++;
                var emu = group.Emu;
                var unit = new EssUnitConfig
                {
                    Name = string.IsNullOrWhiteSpace(emu.Label) ? $"Unit-{unitIndex}" : emu.Label,
                    StationSectionIndex = TopologyElectricalMapper.ResolveEmuStationSection(project, electricalMapping, emu.Id)
                };

                // 单元断路器仍按 emuId 归入本单元（排除组级绑定；至多 1 台，保存校验已保证）。
                // 电表已解耦为独立只读表计，不再产生单元表镜像。
                var unitBreaker = project.Nodes.FirstOrDefault(n =>
                    n.TemplateId == "ac_breaker" &&
                    TopologyParamHelper.GetString(n.Parameters, "emuId") == emu.Id &&
                    string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(n.Parameters, "groupId")));
                unit.HasUnitBreaker = unitBreaker != null;
                unit.UnitBreakerName = NodeDisplayName(unitBreaker);
                unit.HasUnitMeter = false;
                unit.UnitMeterName = null;
                unit.UnitMeterSourceBusId = null;
                unit.UnitMeterDirection = MeterDirection.Forward;

                var runtimePcs = PcsInRuntimeOrder(project, emu, group.Pcs);

                var usedBms = new HashSet<string>(StringComparer.Ordinal);
                int linkedBms = 0;
                int pcsSeq = 0;

                var unitGroups = project.Nodes
                    .Where(n => n.TemplateId == "emu_group" && TopologyParamHelper.GetString(n.Parameters, "emuId") == emu.Id)
                    .OrderBy(n => n.Y).ThenBy(n => n.X)
                    .ToList();

                if (unitGroups.Count > 0)
                {
                    // 分组成配置：PCS 按 groupId 归组，组顺序即扁平 PcsList 展开顺序
                    foreach (var groupNode in unitGroups)
                    {
                        var groupCfg = new EmuGroupConfig
                        {
                            Name = !string.IsNullOrWhiteSpace(groupNode.Label) ? groupNode.Label
                                : TopologyParamHelper.GetString(groupNode.Parameters, "name", groupNode.Id)
                        };
                        var groupBreaker = project.Nodes.FirstOrDefault(n =>
                            n.TemplateId == "ac_breaker" && TopologyParamHelper.GetString(n.Parameters, "groupId") == groupNode.Id);
                        groupCfg.BreakerName = NodeDisplayName(groupBreaker);

                        foreach (var pcs in runtimePcs.Where(p =>
                            TopologyParamHelper.GetString(p.Parameters, "groupId") == groupNode.Id))
                        {
                            pcsSeq++;
                            AddPcsWithBms(project, groupCfg.Pcs, groupCfg.Bms, pcs, unitIndex, pcsSeq, usedBms, ref linkedBms);
                        }
                        unit.Groups.Add(groupCfg);
                    }

                    // 未选分组的 PCS 归入合成「直挂」组，保证扁平展开不丢 PCS
                    var ungrouped = runtimePcs
                        .Where(p => string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(p.Parameters, "groupId")))
                        .ToList();
                    if (ungrouped.Count > 0)
                    {
                        var direct = new EmuGroupConfig { Name = "直挂" };
                        foreach (var pcs in ungrouped)
                        {
                            pcsSeq++;
                            AddPcsWithBms(project, direct.Pcs, direct.Bms, pcs, unitIndex, pcsSeq, usedBms, ref linkedBms);
                        }
                        unit.Groups.Add(direct);
                    }
                }
                else
                {
                    foreach (var pcs in runtimePcs)
                    {
                        pcsSeq++;
                        AddPcsWithBms(project, unit.Pcs, unit.Bms, pcs, unitIndex, pcsSeq, usedBms, ref linkedBms);
                    }
                }

                var splitXfmrs = project.Nodes
                    .Where(n =>
                        TopologyTemplates.IsSplitTransformer(n.TemplateId) &&
                        TopologyParamHelper.GetString(n.Parameters, "emuId") == emu.Id)
                    .OrderBy(n => n.Y).ThenBy(n => n.X)
                    .Take(TopologyTemplates.MaxSplitTransformersPerEmu)
                    .ToList();
                if (splitXfmrs.Count > 0)
                {
                    var claimed = new HashSet<int>();
                    var splitCfgs = new List<SplitTransformerRuntimeConfig>();
                    foreach (var splitXfmr in splitXfmrs)
                    {
                        var cfg = ToSplitRuntime(project, splitXfmr, runtimePcs, claimed);
                        splitCfgs.Add(cfg);
                        foreach (var i in cfg.LeftEarPcsIndices.Concat(cfg.RightEarPcsIndices))
                            claimed.Add(i);
                    }

                    for (int i = 0; i < runtimePcs.Count; i++)
                    {
                        if (claimed.Add(i))
                            splitCfgs[0].LeftEarPcsIndices.Add(i);
                    }

                    unit.SplitTransformers = splitCfgs;
                    unit.SplitTransformer = splitCfgs[0];
                    unit.UnitTransformerName = splitCfgs[0].Name;
                    foreach (var cfg in splitCfgs)
                    {
                        overlay.Notes.Add(
                            $"{unit.Name}: 双耳变压器「{cfg.Name}」· 左耳 支路×{cfg.LeftEarPcsIndices.Count} · 右耳 支路×{cfg.RightEarPcsIndices.Count}");
                    }
                }

                overlay.EssUnits.Add(unit);
                string groupSummary = unit.HasGroups
                    ? $" · 分组×{unit.Groups.Count}（{string.Join("、", unit.Groups.Select(g => $"{g.Name}: 支路×{g.PcsCount}"))}）"
                    : string.Empty;
                overlay.Notes.Add($"{unit.Name}: 支路×{unit.Pcs.Count + unit.Groups.Sum(g => g.Pcs.Count)} · BMS×{linkedBms}（每条支路对齐 1 路 BMS，未连线时用默认补齐）"
                    + $" · 单元断路器：{unit.UnitBreakerName ?? "未绑定"}{groupSummary}"
                    + (stationSections.Count > 1 ? $" · 站用分段 {unit.StationSectionIndex + 1}" : ""));
            }

            // 无 PCS 归入的 EMU 节点不生成单元，仅提示
            foreach (var emu in emus.Where(e => emusWithPcs.All(g => g.Emu.Id != e.Id)))
                overlay.Notes.Add($"EMU「{(string.IsNullOrWhiteSpace(emu.Label) ? emu.Id : emu.Label)}」无归属 PCS，已跳过");

            string message = overlay.EssUnits.Count > 0 && pvCount > 0
                ? $"已生成 {overlay.EssUnits.Count} 个储能单元、{pvCount} 个光伏单元配置"
                : overlay.EssUnits.Count > 0
                    ? $"已生成 {overlay.EssUnits.Count} 个储能单元配置"
                    : $"已展开 {pvCount} 个光伏单元运行时配置";
            return (overlay, new TopologyValidationResult
            {
                Ok = true,
                Message = message,
                Details = overlay.Notes.ToList()
            });
        }

        /// <summary>
        /// STS 节点 → 运行时支路。有端口连线时从 A/B 输入母线及受保护负载节点解析；
        /// 无端口连线时保持旧式属性表参数行为。
        /// </summary>
        internal static StsBranchRuntimeConfig BuildStsBranchConfig(
            TopologyProject project, TopologyNode node, int oneBasedIndex)
        {
            var cfg = BuildStsBranchConfig(node, oneBasedIndex);
            cfg.TopologyNodeId = node.Id;
            if (!TopologyStsConnections.UsesPortConnections(project, node))
                return cfg;

            var error = TopologyStsConnections.Resolve(project, node, out var binding);
            if (error != null || binding == null)
                throw new InvalidOperationException(error?.Message ?? "STS 端口接线尚未解析");
            cfg.SourceABusId = binding.SourceARuntimeBusId;
            cfg.SourceBBusId = binding.SourceBRuntimeBusId;
            cfg.ProtectedLoadActivePowerKw = binding.ProtectedLoadActivePowerKw;
            cfg.ProtectedLoadReactivePowerKvar = binding.ProtectedLoadReactivePowerKvar;
            cfg.OutputNetwork = TopologyStsOutputAssets.Build(project, node, oneBasedIndex);
            return cfg;
        }

        /// <summary>组态「STS」属性表参数 → 旧式运行时配置；端口接线工程由带 project 的重载覆盖 A/B 与负载。</summary>
        internal static StsBranchRuntimeConfig BuildStsBranchConfig(TopologyNode node, int oneBasedIndex)
        {
            var p = node.Parameters;
            int poles = (int)Math.Round(TopologyParamHelper.GetDouble(p, "poleCount", 0));
            string preferred = TopologyParamHelper.GetString(p, "preferredSource", "A");
            return new StsBranchRuntimeConfig
            {
                Id = $"sts{oneBasedIndex}",
                SourceABusId = TopologyParamHelper.GetString(p, "sourceABusId").Trim(),
                SourceBBusId = TopologyParamHelper.GetString(p, "sourceBBusId").Trim(),
                ProtectedLoadActivePowerKw = TopologyParamHelper.GetDouble(p, "protectedLoadActivePowerKw", 0),
                ProtectedLoadReactivePowerKvar = TopologyParamHelper.GetDouble(p, "protectedLoadReactivePowerKvar", 0),
                Device = new StsDeviceConfig
                {
                    Name = string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(p, "name"))
                        ? (string.IsNullOrWhiteSpace(node.Label) ? $"STS{oneBasedIndex}" : node.Label)
                        : TopologyParamHelper.GetString(p, "name"),
                    VoltageProfileId = TopologyParamHelper.GetString(p, "voltageProfileId", StsVoltageProfileCatalog.Mv35kId),
                    RatedCurrentA = TopologyParamHelper.GetDouble(p, "ratedCurrentA", 1000),
                    RatedConductionLossKw = TopologyParamHelper.GetDouble(p, "ratedConductionLossKw", 0),
                    PoleCount = poles,
                    PreferredSource = string.Equals(preferred, "B", StringComparison.OrdinalIgnoreCase)
                        ? StsSourceId.B
                        : StsSourceId.A,
                    AutoTransferEnabled = TopologyParamHelper.GetBool(p, "autoTransferEnabled", true),
                    AutoRetransferEnabled = TopologyParamHelper.GetBool(p, "autoRetransferEnabled", false),
                    AutoRetransferDelaySec = TopologyParamHelper.GetDouble(p, "autoRetransferDelaySec", 30)
                }
            };
        }

        /// <summary>组态「柴发机组」参数 → 运行时配置；缺失参数使用模型默认值。</summary>
        internal static DieselGeneratorConfig BuildDieselGeneratorConfig(TopologyProject project, TopologyNode node)
        {
            var d = new DieselGeneratorConfig();
            var p = node.Parameters;
            string name = TopologyParamHelper.GetString(p, "name");
            if (string.IsNullOrWhiteSpace(name))
                name = string.IsNullOrWhiteSpace(node.Label) ? d.Name : node.Label;

            return new DieselGeneratorConfig
            {
                Name = name,
                HostBusId = TopologyStsConnections.FindDirectStsInput(project, node) is { Source: StsSourceId.A }
                    ? RuntimeBusIds.Station35Mains
                    : RuntimeBusIds.Station35,
                AcNominalLineVoltageV = TopologyParamHelper.GetDouble(p, "acNominalLineVoltageV", d.AcNominalLineVoltageV),
                FrequencyNominalHz = TopologyParamHelper.GetDouble(p, "frequencyNominalHz", d.FrequencyNominalHz),
                RatedPowerKw = TopologyParamHelper.GetDouble(p, "ratedPowerKw", d.RatedPowerKw),
                RatedPowerFactor = TopologyParamHelper.GetDouble(p, "ratedPowerFactor", d.RatedPowerFactor),
                MinActivePowerKw = TopologyParamHelper.GetDouble(p, "minActivePowerKw", d.MinActivePowerKw),
                MaxActivePowerKw = TopologyParamHelper.GetDouble(p, "maxActivePowerKw", d.MaxActivePowerKw),
                RampKwPerSec = TopologyParamHelper.GetDouble(p, "rampKwPerSec", d.RampKwPerSec),
                StartDelaySec = TopologyParamHelper.GetDouble(p, "startDelaySec", d.StartDelaySec),
                StartTimeoutSec = TopologyParamHelper.GetDouble(p, "startTimeoutSec", d.StartTimeoutSec),
                WarmupSec = TopologyParamHelper.GetDouble(p, "warmupSec", d.WarmupSec),
                SyncVoltageTolerancePercent = TopologyParamHelper.GetDouble(p, "syncVoltageTolerancePercent", d.SyncVoltageTolerancePercent),
                SyncFrequencyToleranceHz = TopologyParamHelper.GetDouble(p, "syncFrequencyToleranceHz", d.SyncFrequencyToleranceHz),
                SyncPhaseAngleToleranceDeg = TopologyParamHelper.GetDouble(p, "syncPhaseAngleToleranceDeg", d.SyncPhaseAngleToleranceDeg),
                SyncSlipHz = TopologyParamHelper.GetDouble(p, "syncSlipHz", d.SyncSlipHz),
                SyncPhasePullHzPerDeg = TopologyParamHelper.GetDouble(p, "syncPhasePullHzPerDeg", d.SyncPhasePullHzPerDeg),
                InitialPhaseAngleDeg = TopologyParamHelper.GetDouble(p, "initialPhaseAngleDeg", d.InitialPhaseAngleDeg),
                SyncConfirmSec = TopologyParamHelper.GetDouble(p, "syncConfirmSec", d.SyncConfirmSec),
                SyncTimeoutSec = TopologyParamHelper.GetDouble(p, "syncTimeoutSec", d.SyncTimeoutSec),
                UnloadSec = TopologyParamHelper.GetDouble(p, "unloadSec", d.UnloadSec),
                CooldownSec = TopologyParamHelper.GetDouble(p, "cooldownSec", d.CooldownSec),
                ReversePowerAlarmThresholdKw = TopologyParamHelper.GetDouble(
                    p, "reversePowerAlarmThresholdKw", d.ReversePowerAlarmThresholdKw),
                EnableIslandMode = TopologyParamHelper.GetBool(p, "enableIslandMode", d.EnableIslandMode),
                IslandLossConfirmSec = TopologyParamHelper.GetDouble(p, "islandLossConfirmSec", d.IslandLossConfirmSec),
                IslandVoltageRampSec = TopologyParamHelper.GetDouble(p, "islandVoltageRampSec", d.IslandVoltageRampSec),
                IslandVoltageMinPu = TopologyParamHelper.GetDouble(p, "islandVoltageMinPu", d.IslandVoltageMinPu),
                IslandVoltageMaxPu = TopologyParamHelper.GetDouble(p, "islandVoltageMaxPu", d.IslandVoltageMaxPu),
                IslandFrequencyMinHz = TopologyParamHelper.GetDouble(p, "islandFrequencyMinHz", d.IslandFrequencyMinHz),
                IslandFrequencyMaxHz = TopologyParamHelper.GetDouble(p, "islandFrequencyMaxHz", d.IslandFrequencyMaxHz),
                IslandBuildConfirmSec = TopologyParamHelper.GetDouble(p, "islandBuildConfirmSec", d.IslandBuildConfirmSec),
                IslandLoadPickupDelaySec = TopologyParamHelper.GetDouble(p, "islandLoadPickupDelaySec", d.IslandLoadPickupDelaySec),
                IslandLoadPickupIntervalSec = TopologyParamHelper.GetDouble(p, "islandLoadPickupIntervalSec", d.IslandLoadPickupIntervalSec),
                GridRestoreVoltageMinPu = TopologyParamHelper.GetDouble(p, "gridRestoreVoltageMinPu", d.GridRestoreVoltageMinPu),
                GridRestoreVoltageMaxPu = TopologyParamHelper.GetDouble(p, "gridRestoreVoltageMaxPu", d.GridRestoreVoltageMaxPu),
                GridRestoreFrequencyMinHz = TopologyParamHelper.GetDouble(p, "gridRestoreFrequencyMinHz", d.GridRestoreFrequencyMinHz),
                GridRestoreFrequencyMaxHz = TopologyParamHelper.GetDouble(p, "gridRestoreFrequencyMaxHz", d.GridRestoreFrequencyMaxHz),
                GridRestoreConfirmSec = TopologyParamHelper.GetDouble(p, "gridRestoreConfirmSec", d.GridRestoreConfirmSec),
                AutoReconnectOnGridRestore = TopologyParamHelper.GetBool(p, "autoReconnectOnGridRestore", d.AutoReconnectOnGridRestore)
            };
        }

        /// <summary>
        /// 添加 1 台 PCS 及其对齐 BMS：槽位名按单元内全局序号生成，BMS 沿 DC 连线查找且全单元不重复占用。
        /// </summary>
        private static void AddPcsWithBms(
            TopologyProject project,
            List<Configuration.PcsDeviceConfig> pcsList,
            List<BmsDeviceConfig> bmsList,
            TopologyNode pcs,
            int unitIndex,
            int pcsSeq,
            HashSet<string> usedBms,
            ref int linkedBms)
        {
            char slot = (char)('A' + Math.Min(pcsSeq - 1, 25));
            pcsList.Add(new Configuration.PcsDeviceConfig
            {
                Name = string.IsNullOrWhiteSpace(pcs.Label) ? $"PCS-{unitIndex}{slot}" : pcs.Label
            });
            // BMS 与 PCS 按位对齐：沿该 PCS 的 DC 连线找 1 台未占用的 BMS，缺位用默认配置补齐
            var bms = FindBmsForPcs(project, pcs.Id).FirstOrDefault(b => !usedBms.Contains(b.Id));
            if (bms != null)
            {
                linkedBms++;
                usedBms.Add(bms.Id);
            }
            bmsList.Add(ToBmsConfig(bms, $"BMS-{unitIndex}{slot}"));
        }

        /// <summary>组态「计量方向」→ 运行时枚举；缺省、空串或非法值一律按正向兼容。</summary>
        internal static MeterDirection ParseMeterDirection(TopologyNode? node)
        {
            if (node == null)
                return MeterDirection.Forward;
            var raw = TopologyParamHelper.GetString(node.Parameters, "direction", "Forward");
            return Enum.TryParse<MeterDirection>(raw, ignoreCase: true, out var direction)
                ? direction
                : MeterDirection.Forward;
        }

        private static MeterInstanceConfig CloneMeterInstance(MeterInstanceConfig source) => new()
        {
            NodeId = source.NodeId,
            Index = source.Index,
            Name = source.Name,
            MountDescription = source.MountDescription,
            ReportedQuantity = source.ReportedQuantity,
            Direction = source.Direction,
            BurdenVa = source.BurdenVa,
            AccuracyClass = source.AccuracyClass,
            SourceBusId = source.SourceBusId,
            SourceTopologyBusId = source.SourceTopologyBusId,
            Pt = new PtConfig
            {
                PrimaryLineVoltageV = source.Pt.PrimaryLineVoltageV,
                SecondaryLineVoltageV = source.Pt.SecondaryLineVoltageV,
                Connection = source.Pt.Connection
            },
            Ct = new CtConfig
            {
                PrimaryCurrentA = source.Ct.PrimaryCurrentA,
                SecondaryCurrentA = source.Ct.SecondaryCurrentA
            }
        };

        private static string? NodeDisplayName(TopologyNode? node)
        {
            if (node == null) return null;
            var name = TopologyParamHelper.GetString(node.Parameters, "name");
            return !string.IsNullOrWhiteSpace(node.Label) ? node.Label
                : !string.IsNullOrWhiteSpace(name) ? name
                : node.Id;
        }

        /// <summary>
        /// 与 <see cref="Configuration.SimulatorConfig.GetPcsDeviceConfigs"/> 相同：分组按 Y/X，组内保持传入列表顺序。
        /// </summary>
        internal static List<TopologyNode> PcsInRuntimeOrder(
            TopologyProject project, TopologyNode emu, List<TopologyNode> unitPcs)
        {
            var unitGroups = project.Nodes
                .Where(n => n.TemplateId == "emu_group" && TopologyParamHelper.GetString(n.Parameters, "emuId") == emu.Id)
                .OrderBy(n => n.Y).ThenBy(n => n.X)
                .ToList();
            if (unitGroups.Count == 0)
                return unitPcs.ToList();

            var ordered = new List<TopologyNode>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var groupNode in unitGroups)
            {
                foreach (var pcs in unitPcs.Where(p =>
                    TopologyParamHelper.GetString(p.Parameters, "groupId") == groupNode.Id))
                {
                    if (seen.Add(pcs.Id))
                        ordered.Add(pcs);
                }
            }

            foreach (var pcs in unitPcs)
            {
                if (string.IsNullOrWhiteSpace(TopologyParamHelper.GetString(pcs.Parameters, "groupId"))
                    && seen.Add(pcs.Id))
                    ordered.Add(pcs);
            }

            return ordered;
        }

        private static SplitTransformerRuntimeConfig ToSplitRuntime(
            TopologyProject project,
            TopologyNode split,
            List<TopologyNode> unitPcs,
            HashSet<int> claimed)
        {
            var leftBus = FindBusOnEar(project, split.Id, left: true);
            var rightBus = FindBusOnEar(project, split.Id, left: false);
            var leftPcs = PcsIndicesOnBus(project, leftBus, unitPcs)
                .Where(i => !claimed.Contains(i))
                .ToList();
            var rightPcs = PcsIndicesOnBus(project, rightBus, unitPcs)
                .Where(i => !claimed.Contains(i) && !leftPcs.Contains(i))
                .ToList();

            return new SplitTransformerRuntimeConfig
            {
                Present = true,
                Name = NodeDisplayName(split),
                PrimaryVoltage = TopologyParamHelper.GetDouble(split.Parameters, "primaryVoltage", 35000),
                SecondaryVoltage = TopologyParamHelper.GetDouble(split.Parameters, "secondaryVoltage", 690),
                RatedPowerKva = TopologyParamHelper.GetDouble(split.Parameters, "ratedPowerKva", 6300),
                ImpedancePercent = TopologyParamHelper.GetDouble(split.Parameters, "impedancePercent", 6),
                SplitImpedancePercent = TopologyParamHelper.GetDouble(split.Parameters, "splitImpedancePercent", 8),
                SplitRatio = TopologyParamHelper.GetDouble(split.Parameters, "splitRatio", 0.5),
                NoLoadLoss = TopologyParamHelper.GetDouble(split.Parameters, "noLoadLossW", 80),
                LoadLoss = TopologyParamHelper.GetDouble(split.Parameters, "loadLossW", 400),
                LeftEarPcsIndices = leftPcs,
                RightEarPcsIndices = rightPcs
            };
        }

        private static TopologyNode? FindBusOnEar(TopologyProject project, string xfmrId, bool left)
        {
            foreach (var e in project.Edges)
            {
                string? xfmrPort;
                string otherId;
                if (e.FromNodeId == xfmrId) { xfmrPort = e.FromPortId; otherId = e.ToNodeId; }
                else if (e.ToNodeId == xfmrId) { xfmrPort = e.ToPortId; otherId = e.FromNodeId; }
                else continue;

                bool match = left
                    ? TopologyTemplates.IsSplitLeftEarPort(xfmrPort)
                    : TopologyTemplates.IsSplitRightEarPort(xfmrPort);
                if (!match) continue;
                var other = project.Nodes.FirstOrDefault(n => n.Id == otherId);
                if (other?.TemplateId == "ac_bus")
                    return other;
            }
            return null;
        }

        private static List<int> PcsIndicesOnBus(
            TopologyProject project, TopologyNode? bus, List<TopologyNode> unitPcs)
        {
            var result = new List<int>();
            if (bus == null) return result;
            var neighborIds = Neighbors(project, bus.Id).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < unitPcs.Count; i++)
            {
                if (neighborIds.Contains(unitPcs[i].Id))
                    result.Add(i);
            }
            return result;
        }

        internal static List<TopologyNode> FindBmsForPcs(TopologyProject project, string pcsId)
        {
            // PCS —dc→ DC母线 —dc→ BMS，或 PCS 直接连 BMS
            var neighborIds = Neighbors(project, pcsId).ToHashSet();
            var dcBuses = project.Nodes.Where(n => n.TemplateId == "dc_bus" && neighborIds.Contains(n.Id)).Select(n => n.Id).ToHashSet();

            var bms = new List<TopologyNode>();
            foreach (var n in project.Nodes.Where(n => n.TemplateId == "bms"))
            {
                var nb = Neighbors(project, n.Id).ToHashSet();
                if (nb.Contains(pcsId) || nb.Overlaps(dcBuses))
                    bms.Add(n);
            }

            return bms.OrderBy(n => n.X).ThenBy(n => n.Y).ToList();
        }

        private static IEnumerable<string> Neighbors(TopologyProject project, string nodeId)
        {
            foreach (var e in project.Edges)
            {
                if (e.FromNodeId == nodeId) yield return e.ToNodeId;
                else if (e.ToNodeId == nodeId) yield return e.FromNodeId;
            }
        }

        internal static BmsDeviceConfig ToBmsConfig(TopologyNode? node, string fallbackName)
        {
            if (node == null) return new BmsDeviceConfig { Name = fallbackName };
            var p = node.Parameters;
            return new BmsDeviceConfig
            {
                Name = TopologyParamHelper.GetString(p, "name", string.IsNullOrWhiteSpace(node.Label) ? fallbackName : node.Label),
                ClusterCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "clusterCount", 12)),
                PackCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "packCount", 4)),
                CellSeriesCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "cellSeriesCount", 104)),
                CellParallelCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "cellParallelCount", 1)),
                CellNominalVoltage = TopologyParamHelper.GetDouble(p, "cellNominalVoltage", 3.2),
                CellNominalCapacity = TopologyParamHelper.GetDouble(p, "cellNominalCapacity", 314),
                CellInitialSoc = TopologyParamHelper.GetDouble(p, "cellInitialSoc", 0.5),
                PackInternalResistance = TopologyParamHelper.GetDouble(p, "packInternalResistance", 0.05),
                ClusterInternalResistance = TopologyParamHelper.GetDouble(p, "clusterInternalResistance", 0.1),
                RackInternalResistance = TopologyParamHelper.GetDouble(p, "rackInternalResistance", 0.02)
            };
        }

        internal static PvUnitRuntimeConfig ToDirectPvPcsUnit(
            TopologyProject project, TopologyNode pcs, int index)
        {
            var array = TopologyValidator.DirectNeighbors(project, pcs.Id)
                .FirstOrDefault(n => n.TemplateId == "pv_array");
            double ratedKw = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsRatedPowerKw", 320);
            double acV = TopologyParamHelper.GetDouble(pcs.Parameters, "acVoltage", 690);
            return new PvUnitRuntimeConfig
            {
                Name = string.IsNullOrWhiteSpace(pcs.Label) ? $"PV-{index}" : pcs.Label,
                InverterCount = 1,
                StringCount = array == null ? 16 : (int)Math.Max(1, TopologyParamHelper.GetDouble(array.Parameters, "stringCount", 16)),
                ModulesPerString = array == null ? 30 : (int)Math.Max(1, TopologyParamHelper.GetDouble(array.Parameters, "modulesPerString", 30)),
                InverterRatedPowerKw = ratedKw,
                InverterRatedReactivePowerKvar = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsRatedReactivePowerKvar", ratedKw),
                InverterMaxPowerKw = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsMaxPowerKw", Math.Max(ratedKw, 352)),
                InverterEfficiency = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsEfficiency", 0.99),
                InverterAcVoltageV = acV,
                UnitXfPrimaryV = acV,
                UnitXfSecondaryV = acV,
                UnitXfRatedKva = ratedKw,
                UnitXfNoLoadLossW = 0,
                UnitXfLoadLossW = 0,
                UnitXfImpedancePercent = 5,
                UnitXfNoLoadCurrentPercent = 2,
                DcVoltageMin = TopologyParamHelper.GetDouble(pcs.Parameters, "dcVoltageMin", 500),
                DcVoltageMax = TopologyParamHelper.GetDouble(pcs.Parameters, "dcVoltageMax", 1500),
                ModuleModel = array == null
                    ? "TSM-NEG21C.20Q"
                    : TopologyParamHelper.GetString(array.Parameters, "moduleModel", "TSM-NEG21C.20Q"),
                GroundAlbedo = array == null ? 0 : Math.Clamp(TopologyParamHelper.GetDouble(array.Parameters, "groundAlbedo", 0), 0, 1),
                OperatingYears = array == null ? 0 : Math.Max(0, TopologyParamHelper.GetDouble(array.Parameters, "operatingYears", 0))
            };
        }

        internal static PvUnitRuntimeConfig ToPvBranchUnit(
            TopologyProject project, TopologyValidator.PvBranchGroup group, int index)
        {
            var pvu = group.Unit;
            var pcs = group.Branches[0];
            var array = group.Arrays.FirstOrDefault();
            var xf = TopologyValidator.TransformersOfPvu(project, pvu.Id).FirstOrDefault();
            var xp = xf?.Parameters ?? new Dictionary<string, object?>();
            double ratedKw = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsRatedPowerKw", 320);
            int count = group.Branches.Count;
            double secondary = TopologyParamHelper.GetDouble(xp, "secondaryVoltage", 690);
            return new PvUnitRuntimeConfig
            {
                Name = string.IsNullOrWhiteSpace(pvu.Label) ? $"PV-{index}" : pvu.Label,
                InverterCount = count,
                StringCount = array == null ? 16 : (int)Math.Max(1, TopologyParamHelper.GetDouble(array.Parameters, "stringCount", 16)),
                ModulesPerString = array == null ? 30 : (int)Math.Max(1, TopologyParamHelper.GetDouble(array.Parameters, "modulesPerString", 30)),
                InverterRatedPowerKw = ratedKw,
                InverterRatedReactivePowerKvar = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsRatedReactivePowerKvar", ratedKw),
                InverterMaxPowerKw = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsMaxPowerKw", 352),
                InverterEfficiency = TopologyParamHelper.GetDouble(pcs.Parameters, "pcsEfficiency", 0.99),
                InverterAcVoltageV = secondary,
                UnitXfPrimaryV = TopologyParamHelper.GetDouble(xp, "primaryVoltage", 35000),
                UnitXfSecondaryV = secondary,
                UnitXfRatedKva = TopologyParamHelper.GetDouble(xp, "ratedPowerKva", count * ratedKw),
                UnitXfNoLoadLossW = TopologyParamHelper.GetDouble(xp, "noLoadLossW", 100),
                UnitXfLoadLossW = TopologyParamHelper.GetDouble(xp, "loadLossW", 200),
                UnitXfImpedancePercent = TopologyParamHelper.GetDouble(xp, "impedancePercent", 5),
                UnitXfNoLoadCurrentPercent = 2,
                DcVoltageMin = TopologyParamHelper.GetDouble(pcs.Parameters, "dcVoltageMin", 500),
                DcVoltageMax = TopologyParamHelper.GetDouble(pcs.Parameters, "dcVoltageMax", 1500),
                ModuleModel = array == null
                    ? "TSM-NEG21C.20Q"
                    : TopologyParamHelper.GetString(array.Parameters, "moduleModel", "TSM-NEG21C.20Q"),
                GroundAlbedo = array == null ? 0 : Math.Clamp(TopologyParamHelper.GetDouble(array.Parameters, "groundAlbedo", 0), 0, 1),
                OperatingYears = array == null ? 0 : Math.Max(0, TopologyParamHelper.GetDouble(array.Parameters, "operatingYears", 0))
            };
        }

        internal static PvUnitRuntimeConfig ToPvUnit(TopologyNode node, int index)
        {
            var p = node.Parameters;
            int invCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "inverterCount", 4));
            double ratedKw = TopologyParamHelper.GetDouble(p, "inverterRatedPowerKw", 320);
            return new PvUnitRuntimeConfig
            {
                Name = string.IsNullOrWhiteSpace(node.Label) ? $"PV-{index}" : node.Label,
                InverterCount = invCount,
                StringCount = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "stringCount", 16)),
                ModulesPerString = (int)Math.Max(1, TopologyParamHelper.GetDouble(p, "modulesPerString", 30)),
                InverterRatedPowerKw = ratedKw,
                InverterRatedReactivePowerKvar = TopologyParamHelper.GetDouble(p, "inverterRatedReactivePowerKvar", ratedKw),
                InverterMaxPowerKw = TopologyParamHelper.GetDouble(p, "inverterMaxPowerKw", 352),
                InverterEfficiency = TopologyParamHelper.GetDouble(p, "inverterEfficiency", 0.99),
                InverterAcVoltageV = TopologyParamHelper.GetDouble(p, "inverterAcVoltage", 690),
                UnitXfPrimaryV = TopologyParamHelper.GetDouble(p, "unitXfPrimaryV", 35000),
                UnitXfSecondaryV = TopologyParamHelper.GetDouble(p, "unitXfSecondaryV", 690),
                UnitXfRatedKva = TopologyParamHelper.GetDouble(p, "unitXfRatedKva", invCount * ratedKw),
                UnitXfNoLoadLossW = TopologyParamHelper.GetDouble(p, "unitXfNoLoadLossW", 100),
                UnitXfLoadLossW = TopologyParamHelper.GetDouble(p, "unitXfLoadLossW", 200),
                UnitXfImpedancePercent = TopologyParamHelper.GetDouble(p, "unitXfImpedancePercent", 5),
                UnitXfNoLoadCurrentPercent = TopologyParamHelper.GetDouble(p, "unitXfNoLoadCurrentPercent", 2),
                DcVoltageMin = TopologyParamHelper.GetDouble(p, "dcVoltageMin", 500),
                DcVoltageMax = TopologyParamHelper.GetDouble(p, "dcVoltageMax", 1500),
                ModuleModel = TopologyParamHelper.GetString(p, "moduleModel", "TSM-NEG21C.20Q"),
                GroundAlbedo = Math.Clamp(TopologyParamHelper.GetDouble(p, "groundAlbedo", 0), 0, 1),
                OperatingYears = Math.Max(0, TopologyParamHelper.GetDouble(p, "operatingYears", 0))
            };
        }

        private static TransformerConfig BuildStationTransformerConfig(TopologyNode xfmrNode)
        {
            var p = xfmrNode.Parameters;
            return new TransformerConfig
            {
                Present = true,
                PrimaryVoltage = TopologyParamHelper.GetDouble(p, "primaryVoltage", 220000),
                SecondaryVoltage = TopologyParamHelper.GetDouble(p, "secondaryVoltage", 35000),
                RatedPower = TopologyParamHelper.GetDouble(p, "ratedPowerKva", 31500),
                ImpedancePercent = TopologyParamHelper.GetDouble(p, "impedancePercent", 4),
                NoLoadLoss = TopologyParamHelper.GetDouble(p, "noLoadLossW", 100),
                LoadLoss = TopologyParamHelper.GetDouble(p, "loadLossW", 200)
            };
        }

        private static TopologyValidationResult Fail(string code, string message) =>
            new() { Ok = false, Code = code, Message = message };
    }
}
