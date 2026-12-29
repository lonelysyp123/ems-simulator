namespace EssSimulator.Web.Topology
{
    /// <summary>交流端口当前由哪一路电源供能；仅描述组态中的电源/合闸路径，不等同于完整机电暂态。</summary>
    public sealed class TopologyAcTerminalState
    {
        public bool Energized { get; init; }
        public double VoltageV { get; init; }
        public double FrequencyHz { get; init; }
        public string? SourceNodeId { get; init; }

        public static TopologyAcTerminalState DeEnergized { get; } = new();
    }

    /// <summary>
    /// 端口级状态传播：电源只在自己的出口提供电压，母线汇合端口，合闸开关把同相供电
    /// 传给对侧，分闸开关不传播，变压器从已带电一次侧推导二次侧电压。
    /// 每个设备只根据自己的端口角色和相邻端口状态更新，不读取整条路径上的设备类型清单。
    /// </summary>
    public static class TopologyStatePropagation
    {
        private static readonly (string First, string Second)[] BreakerPairs =
        {
            ("a", "a2"), ("b", "b2"), ("c", "c2")
        };

        public static TopologyAcTerminalState EvaluateTerminal(
            TopologyProject project, string nodeId, string portId)
        {
            var states = EvaluateAc(project);
            return states.TryGetValue((nodeId, portId), out var state)
                ? state
                : TopologyAcTerminalState.DeEnergized;
        }

        public static IReadOnlyDictionary<(string NodeId, string PortId), TopologyAcTerminalState> EvaluateAc(
            TopologyProject project)
        {
            var states = new Dictionary<(string NodeId, string PortId), TopologyAcTerminalState>();
            var acPorts = CollectAcPorts(project, out var byNode);
            if (acPorts.Count == 0) return states;

            for (int iteration = 0; iteration < 64; iteration++)
            {
                bool changed = false;
                SeedGrids(project, acPorts, states, ref changed);
                PropagateEdges(project, acPorts, states, ref changed);
                foreach (var node in project.Nodes)
                {
                    if (!byNode.TryGetValue(node.Id, out var ports)) continue;
                    if (node.TemplateId == "ac_bus")
                        PropagateBus(node, ports, states, ref changed);
                    else if (node.TemplateId == "ac_breaker")
                        PropagateClosedBreaker(node, ports, states, ref changed);
                    else if (TopologyTemplates.IsTransformerLike(node.TemplateId))
                        PropagateTransformer(node, ports, states, ref changed);
                    else if (node.TemplateId == TopologyTemplates.StsId)
                        PropagateSts(node, ports, states, ref changed);
                }
                if (!changed) break;
            }
            return states;
        }

        private static List<(TopologyNode Node, TopologyPortDef Port)> CollectAcPorts(
            TopologyProject project,
            out Dictionary<string, List<(TopologyNode Node, TopologyPortDef Port)>> byNode)
        {
            var all = new List<(TopologyNode, TopologyPortDef)>();
            byNode = new Dictionary<string, List<(TopologyNode, TopologyPortDef)>>(StringComparer.Ordinal);
            foreach (var node in project.Nodes)
            {
                var tpl = TopologyTemplates.Get(node.TemplateId);
                if (tpl == null) continue;
                var ports = tpl.Ports
                    .Where(p => p.Kind == "ac_phase" && !string.IsNullOrEmpty(p.Phase))
                    .ToList();
                if (ports.Count == 0) continue;
                byNode[node.Id] = ports.Select(p => (node, p)).ToList();
                all.AddRange(ports.Select(p => (node, p)));
            }
            return all;
        }

        private static void SeedGrids(
            TopologyProject project,
            List<(TopologyNode Node, TopologyPortDef Port)> acPorts,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            foreach (var (node, port) in acPorts)
            {
                if (node.TemplateId != "grid" || !port.IsVoltageSourcePort) continue;
                double voltage = TopologyParamHelper.GetDouble(node.Parameters, "outputVoltage", 0);
                if (voltage <= 0) continue;
                double frequency = TopologyParamHelper.GetDouble(node.Parameters, "frequencyHz", 50);
                if (!double.IsFinite(frequency) || frequency <= 0) frequency = 50;
                Merge(states, (node.Id, port.Id), new TopologyAcTerminalState
                {
                    Energized = true,
                    VoltageV = voltage,
                    FrequencyHz = frequency,
                    SourceNodeId = node.Id
                }, ref changed);
            }
        }

        private static void PropagateEdges(
            TopologyProject project,
            List<(TopologyNode Node, TopologyPortDef Port)> acPorts,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            var known = acPorts.ToDictionary(x => (x.Node.Id, x.Port.Id), x => x.Node);
            foreach (var edge in project.Edges)
            {
                var fromKey = (edge.FromNodeId, edge.FromPortId);
                var toKey = (edge.ToNodeId, edge.ToPortId);
                if (!known.ContainsKey(fromKey) || !known.ContainsKey(toKey)) continue;
                if (states.TryGetValue(fromKey, out var fromState) && fromState.Energized)
                    Merge(states, toKey, fromState, ref changed);
                if (states.TryGetValue(toKey, out var toState) && toState.Energized)
                    Merge(states, fromKey, toState, ref changed);
            }
        }

        private static void PropagateBus(
            TopologyNode bus,
            List<(TopologyNode Node, TopologyPortDef Port)> ports,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            foreach (var phaseGroup in ports
                         .Where(x => x.Port.Kind == "ac_phase" && !string.IsNullOrEmpty(x.Port.Phase))
                         .GroupBy(x => x.Port.Phase!, StringComparer.OrdinalIgnoreCase))
            {
                TopologyAcTerminalState? supply = null;
                foreach (var (node, port) in phaseGroup)
                {
                    if (states.TryGetValue((node.Id, port.Id), out var state) && state.Energized)
                    {
                        supply = state;
                        break;
                    }
                }
                if (supply == null) continue;
                foreach (var (node, port) in phaseGroup)
                    Merge(states, (node.Id, port.Id), supply, ref changed);
            }
        }

        private static void PropagateClosedBreaker(
            TopologyNode breaker,
            List<(TopologyNode Node, TopologyPortDef Port)> ports,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            if (!TopologyParamHelper.GetBool(breaker.Parameters, "closed", true)) return;
            var present = ports.Select(x => x.Port.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (first, second) in BreakerPairs)
            {
                if (!present.Contains(first) || !present.Contains(second)) continue;
                var firstKey = (breaker.Id, first);
                var secondKey = (breaker.Id, second);
                if (states.TryGetValue(firstKey, out var firstState) && firstState.Energized)
                    Merge(states, secondKey, firstState, ref changed);
                if (states.TryGetValue(secondKey, out var secondState) && secondState.Energized)
                    Merge(states, firstKey, secondState, ref changed);
            }
        }

        private static void PropagateTransformer(
            TopologyNode transformer,
            List<(TopologyNode Node, TopologyPortDef Port)> ports,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            double secondaryVoltage = TopologyParamHelper.GetDouble(
                transformer.Parameters, "secondaryVoltage", 0);
            if (!double.IsFinite(secondaryVoltage) || secondaryVoltage <= 0) return;

            foreach (var (node, primaryPort) in ports)
            {
                if (!primaryPort.Id.StartsWith("pri_", StringComparison.OrdinalIgnoreCase)) continue;
                var primaryKey = (node.Id, primaryPort.Id);
                if (!states.TryGetValue(primaryKey, out var primaryState) || !primaryState.Energized)
                    continue;

                foreach (var (_, secondaryPort) in ports)
                {
                    if (!string.Equals(secondaryPort.Phase, primaryPort.Phase, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool isSecondary = secondaryPort.Id.StartsWith("sec_", StringComparison.OrdinalIgnoreCase)
                        || secondaryPort.Id.StartsWith("ear_l_", StringComparison.OrdinalIgnoreCase)
                        || secondaryPort.Id.StartsWith("ear_r_", StringComparison.OrdinalIgnoreCase);
                    if (!isSecondary) continue;
                    Merge(states, (node.Id, secondaryPort.Id), new TopologyAcTerminalState
                    {
                        Energized = true,
                        VoltageV = secondaryVoltage,
                        FrequencyHz = primaryState.FrequencyHz,
                        SourceNodeId = node.Id
                    }, ref changed);
                }
            }
        }

        private static void PropagateSts(
            TopologyNode sts,
            List<(TopologyNode Node, TopologyPortDef Port)> ports,
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            ref bool changed)
        {
            foreach (var (_, outputPort) in ports)
            {
                if (!outputPort.Id.StartsWith("out_", StringComparison.OrdinalIgnoreCase)) continue;
                string phase = outputPort.Id.Substring("out_".Length);
                var candidates = new[] { $"a_in_{phase}", $"b_in_{phase}" };
                foreach (var candidate in candidates)
                {
                    if (!states.TryGetValue((sts.Id, candidate), out var inputState) || !inputState.Energized)
                        continue;
                    Merge(states, (sts.Id, outputPort.Id), inputState, ref changed);
                    break;
                }
            }
        }

        private static void Merge(
            Dictionary<(string NodeId, string PortId), TopologyAcTerminalState> states,
            (string NodeId, string PortId) key,
            TopologyAcTerminalState incoming,
            ref bool changed)
        {
            if (!incoming.Energized) return;
            if (states.TryGetValue(key, out var existing) && existing.Energized) return;
            states[key] = incoming;
            changed = true;
        }
    }
}
