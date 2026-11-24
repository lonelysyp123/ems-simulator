using EssSimulator.DataExchange.Adapters;

namespace EssSimulator.DataExchange.Plugins
{
    /// <summary>
    /// 通用聚合字插件：按 word-profiles.json 的 bit → 仿真布尔信号映射组字。
    /// 点表使用 model=bits|arg1=&lt;wordKey&gt;|arg2=&lt;设备根路径&gt;。
    /// </summary>
    public sealed class BitWordPlugin : ITelemetryPlugin
    {
        private readonly IReadOnlyDictionary<string, BitWordProfile> _profiles;

        public BitWordPlugin(IReadOnlyDictionary<string, BitWordProfile> profiles) =>
            _profiles = profiles;

        public bool CanHandle(string wordKey) =>
            !string.IsNullOrWhiteSpace(wordKey) && _profiles.ContainsKey(wordKey);

        public object? Compute(string wordKey, string deviceRoot, ISimulationDataAdapter simulation)
        {
            if (string.IsNullOrWhiteSpace(deviceRoot) ||
                !_profiles.TryGetValue(wordKey, out var profile))
                return null;

            int value = 0;
            foreach (var (bitKey, signal) in profile.Bits)
            {
                if (signal.Unsupported)
                    continue;
                if (!int.TryParse(bitKey, out int bit) || bit < 0 || bit >= profile.Width)
                    continue;

                bool active = false;
                foreach (string signalPath in signal.EffectiveSignals)
                {
                    object? raw = simulation.Read($"{deviceRoot}.{signalPath}");
                    if (raw == null)
                        continue;
                    if (ToBool(raw))
                    {
                        active = true;
                        break;
                    }
                }

                if (signal.ActiveLow)
                    active = !active;
                if (active)
                    value |= 1 << bit;
            }

            return value;
        }

        private static bool ToBool(object value) => value switch
        {
            bool b => b,
            string s when bool.TryParse(s, out bool bv) => bv,
            string s when int.TryParse(s, out int iv) => iv != 0,
            _ => Convert.ToDouble(value) != 0
        };
    }
}
