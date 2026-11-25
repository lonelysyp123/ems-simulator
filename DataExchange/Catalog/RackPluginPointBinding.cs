namespace EssSimulator.DataExchange.Catalog
{
    /// <summary>BMS Rack 级插件的点位绑定；DeviceRootTemplate 中的 rackId 按簇号替换。</summary>
    public sealed class RackPluginPointBinding
    {
        public required MapEntry Entry { get; init; }
        public required string ParamName { get; init; }
        public required string WordKey { get; init; }
        public required string DeviceRootTemplate { get; init; }

        public string ResolveDeviceRoot(int rackIndex) =>
            DeviceRootTemplate.Replace("rackId", rackIndex.ToString(), StringComparison.Ordinal);
    }
}
