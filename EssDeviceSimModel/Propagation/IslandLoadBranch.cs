using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    /// <summary>孤岛可投切负荷的只读快照（供 API/页面显示）。</summary>
    public sealed class IslandLoadSnapshot
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string BusId { get; init; } = "";
        public int Priority { get; init; }
        public double ActivePowerKw { get; init; }
        public double ReactivePowerKvar { get; init; }
        public bool IsConnected { get; init; }
        public bool IsSupplied { get; init; }
    }

    /// <summary>
    /// 35 kV 母线上的可投切孤岛负荷。配置的 P/Q 是消耗量（正数），
    /// 对网络贡献为负；并网时按正常负荷运行，失电转孤岛时由站级控制器按优先级断开/恢复。
    /// </summary>
    public sealed class IslandLoadBranch : IBusPowerContributor
    {
        private readonly IslandLoadConfig _config;
        private bool _isConnected = true;
        private bool _isSupplied;

        internal IslandLoadBranch(IslandLoadConfig config)
        {
            _config = config;
        }

        public string ContributorId => $"islandLoad:{_config.Id}";
        public string Id => _config.Id;
        public string Name => string.IsNullOrWhiteSpace(_config.Name) ? _config.Id : _config.Name;
        public string BusId => _config.BusId;
        public int Priority => _config.Priority;
        public double ActivePowerKw => _config.ActivePowerKw;
        public double ReactivePowerKvar => _config.ReactivePowerKvar;
        public bool IsConnected => _isConnected;
        public bool IsSupplied => _isSupplied;

        public void SetConnected(bool connected) => _isConnected = connected;
        public void SetSupplied(bool supplied) => _isSupplied = supplied;

        public BusPowerContribution GetBusPowerContribution(DeviceStepContext context) =>
            _isConnected
                ? new BusPowerContribution(-_config.ActivePowerKw, -_config.ReactivePowerKvar)
                : new BusPowerContribution(0, 0);

        public IslandLoadSnapshot GetSnapshot() => new()
        {
            Id = _config.Id,
            Name = Name,
            BusId = _config.BusId,
            Priority = _config.Priority,
            ActivePowerKw = _config.ActivePowerKw,
            ReactivePowerKvar = _config.ReactivePowerKvar,
            IsConnected = _isConnected,
            IsSupplied = _isSupplied
        };
    }
}
