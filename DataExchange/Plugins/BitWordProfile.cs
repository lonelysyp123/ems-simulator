using System.Text.Json;
using System.Text.Json.Serialization;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.DataExchange.Plugins
{
    /// <summary>一个协议聚合字（通常 16 位）的位定义 Profile。</summary>
    public sealed class BitWordProfile
    {
        /// <summary>字键，来自 ModelSim 的 arg1。</summary>
        public string WordKey { get; set; } = string.Empty;

        /// <summary>有效位宽，默认 16。</summary>
        public int Width { get; set; } = 16;

        /// <summary>位号（字符串形式便于 JSON 书写）→ 位定义。</summary>
        public Dictionary<string, BitWordSignal> Bits { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>聚合字中的一位：对应仿真模型中的布尔信号。</summary>
    public sealed class BitWordSignal
    {
        /// <summary>单信号写法，兼容既有 Profile。</summary>
        public string Signal { get; set; } = string.Empty;
        /// <summary>多信号写法：任一路为 true 即置位。</summary>
        public List<string> Signals { get; set; } = new();
        public bool ActiveLow { get; set; }
        /// <summary>仿真暂不支持该位；输出恒 0。</summary>
        public bool Unsupported { get; set; }
        public string Description { get; set; } = string.Empty;

        public IReadOnlyList<string> EffectiveSignals
        {
            get
            {
                if (Signals.Count > 0)
                    return Signals;
                return string.IsNullOrWhiteSpace(Signal)
                    ? Array.Empty<string>()
                    : new[] { Signal };
            }
        }
    }

    internal sealed class BitWordProfileFile
    {
        [JsonPropertyName("words")]
        public Dictionary<string, BitWordProfile> Words { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 扫描 pointmaps/models/*/*/word-profiles.json，加载所有型号的聚合字 Profile。
    /// Profile 是纯数据，不按型号写 C# 类。
    /// </summary>
    public static class BitWordProfileCatalog
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static IReadOnlyDictionary<string, BitWordProfile> Load(string? rootOverride = null)
        {
            var root = rootOverride ?? DeviceModelRegistry.FindModelsRoot();
            var result = new Dictionary<string, BitWordProfile>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(root))
                return result;

            foreach (var type in DeviceModelRegistry.ListTypes(root))
            {
                foreach (var model in type.Models)
                {
                    if (string.IsNullOrWhiteSpace(model.WordProfiles))
                        continue;

                    string file = Path.Combine(model.Directory, model.WordProfiles);
                    if (!File.Exists(file))
                        throw new InvalidOperationException($"型号 {type.Id}/{model.Id} 声明的 Profile 不存在: {file}");

                    BitWordProfileFile? doc;
                    try
                    {
                        doc = JsonSerializer.Deserialize<BitWordProfileFile>(File.ReadAllText(file), JsonOpts);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"聚合字 Profile 解析失败: {file}", ex);
                    }

                    if (doc?.Words == null)
                        continue;

                    foreach (var pair in doc.Words)
                    {
                        var profile = pair.Value;
                        if (string.IsNullOrWhiteSpace(pair.Key))
                            throw new InvalidOperationException($"聚合字 Profile 缺少 wordKey: {file}");
                        if (profile.Width is <= 0 or > 16)
                            throw new InvalidOperationException($"聚合字 {pair.Key} 的 Width 必须在 1..16: {file}");

                        profile.WordKey = pair.Key;
                        profile.Bits ??= new Dictionary<string, BitWordSignal>(StringComparer.Ordinal);
                        var seenBits = new HashSet<int>();
                        foreach (var (bitKey, signal) in profile.Bits)
                        {
                            if (!int.TryParse(bitKey, out int bit) || bit < 0 || bit >= profile.Width)
                                throw new InvalidOperationException($"聚合字 {pair.Key} 的位号 {bitKey} 越界: {file}");
                            if (!seenBits.Add(bit))
                                throw new InvalidOperationException($"聚合字 {pair.Key} 的位号 {bit} 重复: {file}");
                            if (!signal.Unsupported && signal.EffectiveSignals.Count == 0)
                                throw new InvalidOperationException($"聚合字 {pair.Key} bit{bit} 缺少 signal/signals: {file}");
                        }

                        if (result.ContainsKey(pair.Key))
                            throw new InvalidOperationException($"聚合字 wordKey 重复: {pair.Key} ({file})");
                        result[pair.Key] = profile;
                    }
                }
            }

            return result;
        }
    }
}
