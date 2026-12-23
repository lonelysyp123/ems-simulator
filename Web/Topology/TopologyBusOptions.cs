using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.Web.Topology
{
    public sealed class TopologyBusOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public double NominalLineVoltageV { get; set; }
        public string NodeId { get; set; } = "";
    }

    /// <summary>给组态 STS 的 bus_select 提供当前工程可映射到径向运行时的同档母线。</summary>
    public static class TopologyBusOptions
    {
        public static List<TopologyBusOption> Build(TopologyProject project)
        {
            var result = new List<TopologyBusOption>();
            if (project == null)
                return result;
            var mapping = TopologyElectricalMapper.Map(project);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in project.Nodes.Where(n => n.TemplateId == "ac_bus"))
            {
                if (!mapping.BusRuntimeIds.TryGetValue(node.Id, out var runtimeId) || !seen.Add(runtimeId))
                    continue;
                double nominal = TopologyParamHelper.GetDouble(node.Parameters, "nominalVoltage", 0);
                if (!double.IsFinite(nominal) || nominal <= 0)
                    continue;
                string label = string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label;
                result.Add(new TopologyBusOption
                {
                    Id = runtimeId,
                    Label = $"{label}（{runtimeId}）",
                    NominalLineVoltageV = nominal,
                    NodeId = node.Id
                });
            }

            if (seen.Contains(RuntimeBusIds.Station35))
            {
                double stationVoltage = result.First(o => o.Id == RuntimeBusIds.Station35).NominalLineVoltageV;
                result.Insert(0, new TopologyBusOption
                {
                    Id = RuntimeBusIds.Station35Mains,
                    Label = $"市电检测等值点（BUS_35_MAINS · 主断上游 {stationVoltage:0} V，仅 A 路）",
                    NominalLineVoltageV = stationVoltage
                });
            }
            return result;
        }
    }
}
