using System.Reflection;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.DataExchange.Plugins
{
    /// <summary>
    /// 阶段 3 校验：Profile 位定义、点表引用、位映射信号、以及 bits 点地址冲突。
    /// 只校验 model=bits 点位，避免把传统点表中刻意的同地址多 bit 误报为错误。
    /// </summary>
    public static class BitWordProfileValidator
    {
        /// <summary>
        /// 校验一个 bank/rack 点表与已加载 Profile。
        /// signalRoots: wordKey → 承载该字 signal 的 CLR 类型；为空时跳过信号属性校验。
        /// </summary>
        public static IReadOnlyList<string> Validate(
            ModbusPointMap pointMap,
            IReadOnlyDictionary<string, BitWordProfile> profiles,
            IReadOnlyDictionary<string, Type>? signalRoots = null)
        {
            var errors = new List<string>();
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int mapIndex = 0; mapIndex < pointMap.RawMaps.Count; mapIndex++)
            {
                var entries = pointMap.RawMaps[mapIndex];
                var lookup = mapIndex == 0
                    ? pointMap.ParamModelLookup
                    : pointMap.RackParamModelLookup;

                foreach (var entry in entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.ParamName) ||
                        !lookup.TryGetValue(entry.ParamName, out var model) ||
                        !string.Equals(model.ModelType, "bits", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.IsNullOrWhiteSpace(model.Arg1))
                    {
                        errors.Add($"{entry.ParamName}: model=bits 缺少 wordKey");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(model.Arg2))
                    {
                        errors.Add($"{entry.ParamName}: model=bits 缺少设备根路径");
                        continue;
                    }
                    referenced.Add(model.Arg1);

                    if (!profiles.TryGetValue(model.Arg1, out var profile))
                    {
                        errors.Add($"{entry.ParamName}: 未找到 Profile wordKey={model.Arg1}");
                        continue;
                    }

                    ValidateProfile(profile, errors);
                    ValidateSignals(profile, signalRoots, errors);
                    ValidateAddress(entries, entry, errors);
                }
            }

            return errors;
        }

        private static void ValidateProfile(BitWordProfile profile, List<string> errors)
        {
            if (profile.Width is <= 0 or > 16)
                errors.Add($"Profile {profile.WordKey}: Width 必须在 1..16");
            if (profile.Bits == null || profile.Bits.Count == 0)
                errors.Add($"Profile {profile.WordKey}: 至少定义一个 bit");

            foreach (var (bitKey, signal) in profile.Bits ?? new Dictionary<string, BitWordSignal>())
            {
                if (!int.TryParse(bitKey, out int bit) || bit < 0 || bit >= profile.Width)
                    errors.Add($"Profile {profile.WordKey}: bit{bitKey} 越界");
                if (!signal.Unsupported && signal.EffectiveSignals.Count == 0)
                    errors.Add($"Profile {profile.WordKey}: bit{bitKey} 缺少 signal/signals");
            }
        }

        private static void ValidateSignals(
            BitWordProfile profile,
            IReadOnlyDictionary<string, Type>? signalRoots,
            List<string> errors)
        {
            if (signalRoots == null || !signalRoots.TryGetValue(profile.WordKey, out var rootType))
                return;

            foreach (var (bitKey, signal) in profile.Bits ?? new Dictionary<string, BitWordSignal>())
            {
                if (signal.Unsupported)
                    continue;
                foreach (string signalPath in signal.EffectiveSignals)
                {
                    if (rootType.GetProperty(signalPath,
                            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) == null)
                        errors.Add($"Profile {profile.WordKey}: bit{bitKey} 信号 {signalPath} 不存在于 {rootType.Name}");
                }
            }
        }

        private static void ValidateAddress(
            IReadOnlyList<MapEntry> entries,
            MapEntry target,
            List<string> errors)
        {
            int targetSpace = AddressOverlapValidator.RegisterSpaceOf(target.FunctionCode);
            if (targetSpace < 0)
                return;
            int targetLength = Math.Max(1, target.Size / 16);
            int targetEnd = target.Address + targetLength;

            foreach (var other in entries)
            {
                if (ReferenceEquals(other, target) ||
                    string.Equals(other.ParamName, target.ParamName, StringComparison.OrdinalIgnoreCase))
                    continue;

                int otherSpace = AddressOverlapValidator.RegisterSpaceOf(other.FunctionCode);
                if (otherSpace != targetSpace)
                    continue;

                int otherLength = Math.Max(1, other.Size / 16);
                int otherEnd = other.Address + otherLength;
                if (target.Address < otherEnd && other.Address < targetEnd)
                {
                    errors.Add(
                        $"{target.ParamName}: 地址 {target.Address} 与 {other.ParamName} 的地址 {other.Address} 冲突");
                }
            }
        }
    }
}
