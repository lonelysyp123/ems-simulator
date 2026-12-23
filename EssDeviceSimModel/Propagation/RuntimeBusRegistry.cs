using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    /// <summary>运行时母线的结构角色，用于脱离名称/电压猜测的业务查找。</summary>
    public enum RuntimeBusRole
    {
        Grid,
        PccSecondary,
        Station,
        EquivalentMains,
        Unit,
        SplitEar
    }

    public sealed record RuntimeBusDescriptor(
        string BusId,
        string DisplayName,
        double NominalLineVoltageV,
        RuntimeBusRole Role,
        string? TopologyNodeId = null);

    /// <summary>
    /// 统一运行时母线目录。当前生成器仍只生成既有径向模板，但所有母线查找、额定值和角色
    /// 从这里读取，不再由调用方通过 35/690 或 ID 前缀二次猜测。后续显式拓扑编译器可替换生成来源。
    /// </summary>
    public sealed class RuntimeBusRegistry
    {
        private readonly Dictionary<string, ElectricalBusNode> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RuntimeBusDescriptor> _descriptors = new(StringComparer.Ordinal);

        public IReadOnlyCollection<ElectricalBusNode> AllNodes => _nodes.Values;
        public IReadOnlyCollection<RuntimeBusDescriptor> AllDescriptors => _descriptors.Values;

        public ElectricalBusNode Add(
            string busId,
            string displayName,
            double nominalLineVoltageV,
            RuntimeBusRole role,
            string? topologyNodeId = null)
        {
            if (string.IsNullOrWhiteSpace(busId))
                throw new ArgumentException("母线 Id 不能为空", nameof(busId));
            if (!double.IsFinite(nominalLineVoltageV) || nominalLineVoltageV <= 0)
                throw new ArgumentOutOfRangeException(nameof(nominalLineVoltageV), "母线额定线电压必须为正有限值");
            var canonical = RuntimeBusIds.Canonicalize(busId);
            if (_nodes.ContainsKey(canonical))
                throw new ArgumentException($"母线 Id 重复：{canonical}", nameof(busId));

            var node = new ElectricalBusNode(canonical, nominalLineVoltageV);
            _nodes.Add(canonical, node);
            _descriptors.Add(canonical, new RuntimeBusDescriptor(
                canonical,
                string.IsNullOrWhiteSpace(displayName) ? canonical : displayName,
                nominalLineVoltageV,
                role,
                topologyNodeId));
            return node;
        }

        public ElectricalBusNode? Find(string? busId)
        {
            if (string.IsNullOrWhiteSpace(busId))
                return null;
            return _nodes.TryGetValue(RuntimeBusIds.Canonicalize(busId), out var node) ? node : null;
        }

        public bool TryGetDescriptor(string? busId, out RuntimeBusDescriptor? descriptor)
        {
            descriptor = null;
            if (string.IsNullOrWhiteSpace(busId))
                return false;
            if (_descriptors.TryGetValue(RuntimeBusIds.Canonicalize(busId), out var value))
            {
                descriptor = value;
                return true;
            }
            return false;
        }
    }
}
