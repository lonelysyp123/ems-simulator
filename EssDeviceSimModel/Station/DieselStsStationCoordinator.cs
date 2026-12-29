using System.Collections.Concurrent;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Propagation;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.EssDeviceSimModel.Station
{
    /// <summary>
    /// 当前工程的默认站级协调器，把原先散落在 EnergyStorageSystem 内的
    /// “柴油机 B 区许可 + 优先级岛负荷 + 过载退 STS + 回并请求”策略原样收拢。
    /// 它仍保留单柴油机/BUS_35 口径，但设备与网络不再直接拥有该策略；
    /// 后续通用容量报价/构网仲裁/其他策略可在 IStationCoordinator 边界上替换。
    /// </summary>
    public sealed class DieselStsStationCoordinator : IStationCoordinator
    {
        private readonly EnergyStorageSystem _host;
        private readonly bool _allowStorageIslandFollow;
        private readonly GridFormingArbiter _gridFormingArbiter = new();
        private readonly ConcurrentDictionary<string, Func<bool>> _stsSourceBAcceptance =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Func<bool>> _stsSourceAAcceptance =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dieselManagedStsBranches =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, StsSourceId> _dieselManagedSides =
            new(StringComparer.OrdinalIgnoreCase);
        private double _islandLoadPickupClockSec;
        private double _islandLoadNextPickupSec;
        private int _islandLoadNextIndex;
        private bool _islandLoadsManaged;

        public DieselStsStationCoordinator(EnergyStorageSystem host, bool allowStorageIslandFollow = true)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _allowStorageIslandFollow = allowStorageIslandFollow;
        }

        public void OnStsBranchAttached(StsProtectedLoadBranch branch)
        {
            ArgumentNullException.ThrowIfNull(branch);
            if (_host.DieselGenerator == null || _host.RadialGraph.DieselGeneratorBus == null)
                return;

            // 直连 STS A 的柴油机独占 BUS_35_MAINS，A 路由柴油机容量许可管理。
            if (_host.RadialGraph.DieselOnDedicatedStsSourceBus
                && string.Equals(RuntimeBusIds.Canonicalize(branch.SourceABusId),
                    RuntimeBusIds.Station35Mains, StringComparison.Ordinal))
            {
                _stsSourceAAcceptance[branch.BranchId] = () => CanDieselAcceptStsLoad(branch, StsSourceId.A);
                _dieselManagedSides[branch.BranchId] = StsSourceId.A;
                return;
            }

            // B 路引用站用母线且存在柴油机时，由柴油机作为默认接载许可来源。
            // 后续调用方 RegisterStsSourceBAcceptance 可覆盖并移出自动过载退出集合。
            if (!_host.RadialGraph.DieselOnDedicatedStsSourceBus
                && string.Equals(RuntimeBusIds.Canonicalize(branch.SourceBBusId),
                    RuntimeBusIds.Station35, StringComparison.Ordinal))
            {
                _stsSourceBAcceptance[branch.BranchId] = () => CanDieselAcceptStsLoad(branch, StsSourceId.B);
                _dieselManagedStsBranches.Add(branch.BranchId);
                _dieselManagedSides[branch.BranchId] = StsSourceId.B;
            }
        }

        public bool IsStsSourceBAccepted(string branchId) =>
            _stsSourceBAcceptance.TryGetValue(branchId, out var gate) && gate();

        /// <summary>该支路的 B 路是否由默认柴油机容量许可托管（而不是通用电源/外部注册策略）。</summary>
        public bool IsStsBranchDieselManaged(string branchId) =>
            _dieselManagedStsBranches.Contains(branchId);

        public bool IsStsSourceAAccepted(string branchId) =>
            _stsSourceAAcceptance.TryGetValue(branchId, out var gate) && gate();

        public bool IsStsBranchDieselManagedOnSide(string branchId, StsSourceId source) =>
            _dieselManagedSides.TryGetValue(branchId, out var managedSide) && managedSide == source;

        public void RegisterStsSourceBAcceptance(string branchId, Func<bool>? acceptance)
        {
            _dieselManagedStsBranches.Remove(branchId);
            if (_dieselManagedSides.TryGetValue(branchId, out var managedSide) && managedSide == StsSourceId.B)
                _dieselManagedSides.TryRemove(branchId, out _);
            if (acceptance == null)
                _stsSourceBAcceptance.TryRemove(branchId, out _);
            else
                _stsSourceBAcceptance[branchId] = acceptance;
        }

        public void RegisterStsSourceAAcceptance(string branchId, Func<bool>? acceptance)
        {
            if (_dieselManagedSides.TryGetValue(branchId, out var managedSide) && managedSide == StsSourceId.A)
                _dieselManagedSides.TryRemove(branchId, out _);
            if (acceptance == null)
                _stsSourceAAcceptance.TryRemove(branchId, out _);
            else
                _stsSourceAAcceptance[branchId] = acceptance;
        }

        /// <summary>等价于原 EnergyStorageSystem.StepDieselGenerator：推进柴油机及站级孤岛联动。</summary>
        public void Step(DateTime simulationTime, TimeSpan elapsed)
        {
            var dg = _host.DieselGenerator;
            if (dg == null)
                return;

            // 柴油机是已确认的独立构网源时，授权非黑启动 PCS 作为本地跟网储能运行；
            // 保留其原 P/Q 目标，PCS 在本地母线无压时仍由自身网侧判据停止。
            var beforeStep = dg.GetSnapshot();
            var formClaims = new List<GridFormingSourceClaim>(_host._pcsList.Count + 1);
            foreach (var pcs in _host._pcsList)
            {
                bool active = pcs.TryGetIslandBusVoltageInjection(out var pcsV, out _) && pcsV > 1.0;
                formClaims.Add(new GridFormingSourceClaim(
                    pcs.DeviceId, GridFormingSourceFamily.Pcs, "pcsstation", Priority: 1, active));
            }
            bool dieselAlreadyForming = beforeStep.IslandGridForming
                && beforeStep.RunState is DieselGeneratorRunState.IslandForming
                    or DieselGeneratorRunState.Islanded;
            formClaims.Add(new GridFormingSourceClaim(
                dg.DeviceId, GridFormingSourceFamily.Diesel, "diesel", Priority: 10, dieselAlreadyForming));
            var grants = _gridFormingArbiter.Arbitrate(formClaims);
            bool pcsForming = grants.Any(g =>
                g.Family == GridFormingSourceFamily.Pcs && g.Role == GridFormingRole.Master);
            bool dedicatedSourceZone = _host.RadialGraph.DieselOnDedicatedStsSourceBus;
            // 仅把同一站用网络的仲裁结果交给柴油机；直连 STS A 的专用电源分区不与站级 PCS 并列。
            dg.SetExternalGridFormingPresence(dedicatedSourceZone ? false : pcsForming);

            bool dieselIslandSource = !dedicatedSourceZone
                && !_host.IsMainBreakerClosed
                && beforeStep.EnableIslandMode
                && beforeStep.IslandGridForming
                && beforeStep.RunState is DieselGeneratorRunState.IslandForming
                    or DieselGeneratorRunState.Islanded;
            foreach (var pcs in _host._pcsList)
            {
                if (pcs is not IStationAuthorizedGridFollower follower)
                    continue;
                follower.SetStationGridFollowerAuthorization(
                    _allowStorageIslandFollow
                    && dieselIslandSource
                    && !pcs.GetCurrentState().BlackStartEnabled);
            }

            _host._loadDevice.RefreshSchedule(simulationTime);
            var (demandP, demandQ) = GetDieselIslandDemand();
            dg.SetIslandLoadDemand(demandP, demandQ);

            var network = _host.ElectricalNetwork;
            var gridAc = network.Grid.Port.Output.Ac?.Internal;
            double gridV = gridAc?.LineVoltageV ?? 0;
            double gridNominalV = network.Grid.NominalLineVoltageV;
            double gridF = gridAc?.FrequencyHz ?? 0;
            double utilityPu = gridV > 1.0 && gridNominalV > 1.0 ? gridV / gridNominalV : 0;
            if (dedicatedSourceZone)
            {
                // 直连 STS A 的柴发不隶属于站用主断/站用母线：对它而言不存在可并网的上游电网，
                // 启动完成后应独立建压 BUS_35_MAINS，不能被主断合闸误判为“并网跟网”。
                var hostBus = _host.RadialGraph.DieselGeneratorBus!;
                dg.SetGridState(hostBus.LineVoltageV, hostBus.FrequencyHz, mainBreakerClosed: false,
                    utilityVoltagePu: 0, utilityFrequencyHz: 0);
            }
            else
            {
                dg.SetGridState(
                    _host.StationBus35LineVoltageV,
                    network.SystemFrequencyHz,
                    _host.IsMainBreakerClosed,
                    utilityPu,
                    gridF > 1.0 ? gridF : network.Grid.NominalFrequencyHz);
            }
            dg.Step(elapsed);

            UpdateIslandLoadController(elapsed);
            (demandP, demandQ) = GetDieselIslandDemand();
            dg.SetIslandLoadDemand(demandP, demandQ);
            RelieveDieselIslandOverloadOnSts(dg);

            if (!dedicatedSourceZone && dg.ConsumeGridReconnectRequest())
                _host.SetMainBreakerClosed(true);
        }

        private (double ActiveKw, double ReactiveKvar) GetDieselIslandDemand()
        {
            if (_host.RadialGraph.DieselOnDedicatedStsSourceBus)
            {
                // 直连 STS A 的柴发独立于站用网络，只承担接在 BUS_35_MAINS 的 A 路受保护支路；
                // 站用基础负荷、站级 PV/PCS 和 IslandLoads 均不在这个隔离电源区内。
                double zoneP = 0, zoneQ = 0;
                string hostBusId = _host.RadialGraph.DieselHostBusId;
                foreach (var branch in _host.StsBranches)
                {
                    if (!string.Equals(RuntimeBusIds.Canonicalize(branch.SourceABusId),
                            hostBusId, StringComparison.Ordinal))
                        continue;
                    var allocation = branch.GetSnapshot().Allocation.SourceA;
                    zoneP += allocation.ActivePowerKw;
                    zoneQ += allocation.ReactivePowerKvar;
                }
                return (zoneP, zoneQ);
            }

            double active = Math.Max(0, -_host._loadDevice.ActivePowerSetpointKw);
            double reactive = -_host._loadDevice.ReactivePowerSetpointKvar;
            // 并网型光伏/PCS 若在孤岛内继续按本地指令注入，会分担柴发需承担的净负荷。
            // PV 使用高压侧口径（已计箱变损耗），PCS 使用自身交流端口当前输出。
            foreach (var pv in _host.PvUnits)
            {
                active -= pv.HvActivePowerKw;
                reactive -= pv.HvReactivePowerKvar;
            }
            foreach (var pcs in _host._pcsList)
            {
                if (pcs.IsBlackStartActive)
                    continue;
                var st = pcs.GetCurrentState();
                if (!double.IsFinite(st.ActivePower) || !double.IsFinite(st.ReactivePower))
                    continue;
                active -= st.ActivePower;
                reactive -= st.ReactivePower;
            }
            foreach (var load in _host.IslandLoads)
            {
                if (!load.IsConnected)
                    continue;
                active += load.ActivePowerKw;
                reactive += load.ReactivePowerKvar;
            }

            foreach (var branch in _host.StsBranches)
            {
                var allocation = branch.GetSnapshot().Allocation.SourceB;
                active += allocation.ActivePowerKw;
                reactive += allocation.ReactivePowerKvar;
            }
            return (active, reactive);
        }

        private static bool DieselIslandCapacityFit(
            double activeKw,
            double reactiveKvar,
            DieselGeneratorDevice dg)
        {
            var capacity = new StationPowerCapacity(dg.ActivePowerLimitKw, dg.RatedApparentPowerKva);
            return capacity.Evaluate(new StationPowerDemand(activeKw, reactiveKvar)).Fits;
        }

        private bool CanDieselAcceptStsLoad(StsProtectedLoadBranch branch, StsSourceId source)
        {
            var dg = _host.DieselGenerator;
            if (dg == null)
                return false;
            var snap = dg.GetSnapshot();
            if (!snap.EnableIslandMode
                || snap.RunState != DieselGeneratorRunState.Islanded
                || !snap.IslandGridForming)
                return false;

            var (active, reactive) = GetDieselIslandDemand();
            if (branch.GetSnapshot().Device.ActiveSource != source)
            {
                // 受保护输出网络包含 PV/储能时，不能拿静态“受保护负载合计”做准入：
                // 应按当前本地下游净交换预测，否则会漏算充电负荷或高估净需求。
                var output = branch.PredictGridExchangeForCapacity();
                var predicted = output != null
                    ? branch.Device.PredictInputDemand(
                        output.NetExchangeActivePowerKw, output.NetExchangeReactivePowerKvar)
                    : branch.Device.PredictInputDemand(
                        branch.ProtectedLoadActivePowerKw,
                        branch.ProtectedLoadReactivePowerKvar);
                active += predicted.ActivePowerKw;
                reactive += predicted.ReactivePowerKvar;
            }
            return DieselIslandCapacityFit(active, reactive, dg);
        }

        /// <summary>
        /// 可投切 IslandLoads 已切至最小后柴油机仍过载时，自动断开由默认 B 许可接入的 STS
        /// 并等待 A 电源；自定义许可的支路不参与该自动退出。
        /// </summary>
        private void RelieveDieselIslandOverloadOnSts(DieselGeneratorDevice dg)
        {
            if (_dieselManagedSides.IsEmpty)
                return;

            var snap = dg.GetSnapshot();
            if (!snap.IslandGridForming
                || snap.RunState != DieselGeneratorRunState.Islanded
                || !snap.IslandOverload)
                return;

            var (active, reactive) = GetDieselIslandDemand();
            if (DieselIslandCapacityFit(active, reactive, dg))
                return;

            bool changed = false;
            var candidates = _host.StsBranches
                .Where(b => _dieselManagedSides.ContainsKey(b.BranchId))
                .OrderByDescending(b => b.ProtectedLoadActivePowerKw)
                .ThenBy(b => b.BranchId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var branch in candidates)
            {
                var device = branch.GetSnapshot().Device;
                if (!_dieselManagedSides.TryGetValue(branch.BranchId, out var managedSide)
                    || device.ActiveSource != managedSide)
                    continue;

                var allocation = managedSide == StsSourceId.A
                    ? branch.GetSnapshot().Allocation.SourceA
                    : branch.GetSnapshot().Allocation.SourceB;
                var target = managedSide == StsSourceId.A ? StsSourceId.B : StsSourceId.A;
                var result = branch.Device.RequestAutomaticCapacityTransfer(
                    target,
                    $"柴发容量不足：已断开 {branch.BranchId} 的 {managedSide} 路，等待 {target} 电源合格后投入");
                if (!result.Accepted)
                    continue;

                active -= allocation.ActivePowerKw;
                reactive -= allocation.ReactivePowerKvar;
                changed = true;
                if (DieselIslandCapacityFit(active, reactive, dg))
                    break;
            }

            if (changed)
                dg.SetIslandLoadDemand(Math.Max(0, active), reactive);
        }

        private void UpdateIslandLoadController(TimeSpan elapsed)
        {
            var dg = _host.DieselGenerator;
            if (dg == null || _host.IslandLoads.Count == 0 || _host.RadialGraph.DieselOnDedicatedStsSourceBus)
                return;

            var snap = dg.GetSnapshot();
            bool managedNow = snap.EnableIslandMode
                && snap.IslandGridForming
                && snap.RunState is DieselGeneratorRunState.IslandForming
                    or DieselGeneratorRunState.Islanded;
            if (managedNow && !_islandLoadsManaged)
            {
                foreach (var load in _host.IslandLoads)
                {
                    load.SetConnected(false);
                    load.SetSupplied(false);
                }
                _islandLoadsManaged = true;
                _islandLoadPickupClockSec = 0;
                _islandLoadNextIndex = 0;
                _islandLoadNextPickupSec = snap.IslandLoadPickupDelaySec;
                return;
            }
            if (!managedNow)
            {
                _islandLoadsManaged = false;
                _islandLoadPickupClockSec = 0;
                _islandLoadNextIndex = 0;
                // 孤岛退出（含停机/故障）不把负荷重新挂到失电母线；只有主断恢复或并网电源恢复后才复归接入。
                if (_host.IsMainBreakerClosed)
                {
                    foreach (var load in _host.IslandLoads)
                        load.SetConnected(true);
                }
                foreach (var load in _host.IslandLoads)
                    load.SetSupplied(false);
                return;
            }

            if (snap.RunState != DieselGeneratorRunState.Islanded)
            {
                foreach (var load in _host.IslandLoads)
                    load.SetSupplied(false);
                return;
            }

            var ordered = _host.IslandLoads
                .OrderBy(l => l.Priority)
                .ThenBy(l => l.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            double dt = Math.Max(0, elapsed.TotalSeconds);
            _islandLoadPickupClockSec += dt;
            while (_islandLoadNextIndex < ordered.Count
                   && _islandLoadPickupClockSec + 1e-9 >= _islandLoadNextPickupSec)
            {
                var candidate = ordered[_islandLoadNextIndex++];
                if (!candidate.IsConnected)
                {
                    var (active, reactive) = GetDieselIslandDemand();
                    if (DieselIslandCapacityFit(
                            active + candidate.ActivePowerKw,
                            reactive + candidate.ReactivePowerKvar,
                            dg))
                        candidate.SetConnected(true);
                }
                _islandLoadNextPickupSec += Math.Max(0, snap.IslandLoadPickupIntervalSec);
                if (snap.IslandLoadPickupIntervalSec <= 0)
                    _islandLoadNextPickupSec = _islandLoadPickupClockSec;
            }

            // 容量变化或新接入负荷后仍越限时，从最低优先级（Priority 最大）向回切除。
            foreach (var load in _host.IslandLoads
                         .Where(l => l.IsConnected)
                         .OrderByDescending(l => l.Priority)
                         .ThenByDescending(l => l.Id, StringComparer.OrdinalIgnoreCase)
                         .ToList())
            {
                var (active, reactive) = GetDieselIslandDemand();
                if (DieselIslandCapacityFit(active, reactive, dg))
                    break;
                load.SetConnected(false);
            }

            foreach (var load in _host.IslandLoads)
                load.SetSupplied(load.IsConnected);
        }
    }
}
