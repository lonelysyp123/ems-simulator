using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;

namespace EssSimulator.EssDeviceSimModel.Solver
{
    /// <summary>
    /// 一段站用母线及其主变运行时实例。0 段沿用 <c>BUS_35</c>/<c>main_transformer</c> 旧标识，
    /// 后续段为 <c>BUS_35_S{n}</c>/<c>station_transformer_s{n}</c>。
    /// </summary>
    public sealed class StationSectionRuntime
    {
        public int Index { get; init; }
        public string BusId { get; init; } = "BUS_35";
        public string Name { get; init; } = "";
        public string TransformerNodeId { get; init; } = "";
        public string TopologyBusId { get; init; } = "";
        public TransformerConfig Config { get; init; } = new();
        public TransformerDevice Transformer { get; init; } = null!;
    }
}
