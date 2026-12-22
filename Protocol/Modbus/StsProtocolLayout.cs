using EssSimulator.Configuration;

namespace EssSimulator.Protocol.Modbus
{
    /// <summary>每台运行时 STS 支路对应一路独立 Modbus 从站，顺序与 StsBranches 一致。</summary>
    public static class StsProtocolLayout
    {
        public const string PointMapFile = "sts.csv";

        public static string ServerName(int index0) => $"simSts{index0 + 1}";

        public static IReadOnlyList<string> EnumerateBranchIds(SimulatorConfig cfg)
        {
            if (cfg?.StsBranches == null)
                return Array.Empty<string>();
            return cfg.StsBranches
                .Select(b => b?.Id ?? string.Empty)
                .ToArray();
        }
    }
}
