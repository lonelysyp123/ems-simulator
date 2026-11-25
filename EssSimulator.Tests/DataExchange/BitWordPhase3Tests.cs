using EssSimulator.DataExchange.Catalog;
using EssSimulator.DataExchange.Plugins;
using EssSimulator.EssDeviceSimModel.Bms;
using EssSimulator.EssSimModelApi.EnergyManagementSystem;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

/// <summary>阶段 3：Profile/点表/信号/地址一致性校验。</summary>
public class BitWordPhase3Tests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("找不到仓库根目录");
    }

    private static string G2ProBankPath =>
        Path.Combine(FindRepoRoot(), "pointmaps", "models", "bms", "g2_pro", "bms_bank.csv");

    private static IReadOnlyDictionary<string, BitWordProfile> Profiles =>
        BitWordProfileCatalog.Load(FindRepoRoot());

    private static IReadOnlyDictionary<string, Type> SignalRoots => new Dictionary<string, Type>
    {
        ["G2Pro.RackFaultSummary1"] = typeof(ClusterAlarms),
        ["G2Pro.RackFaultSummary2"] = typeof(ClusterAlarms),
        ["ModuleWarningWord1"] = typeof(PcsData),
        ["ModuleWarningWord2"] = typeof(PcsData)
    };

    [Fact]
    public void Validator_accepts_g2_pro_profile_points_and_signals()
    {
        var pointMap = new ModbusPointMap(G2ProBankPath, "simBms1", clusterCount: 1);
        var errors = BitWordProfileValidator.Validate(pointMap, Profiles, SignalRoots);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validator_detects_missing_profile()
    {
        var pointMap = new ModbusPointMap(G2ProBankPath, "simBms1", clusterCount: 1);
        var errors = BitWordProfileValidator.Validate(
            pointMap,
            new Dictionary<string, BitWordProfile>(),
            SignalRoots);

        Assert.Contains(errors, e => e.Contains("未找到 Profile"));
    }

    [Fact]
    public void Validator_detects_unknown_signal()
    {
        var original = Profiles["G2Pro.RackFaultSummary1"];
        var bad = new BitWordProfile
        {
            WordKey = original.WordKey,
            Width = original.Width,
            Bits = new Dictionary<string, BitWordSignal>(original.Bits)
            {
                ["0"] = new BitWordSignal { Signal = "NoSuchFault" }
            }
        };
        var profiles = new Dictionary<string, BitWordProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [bad.WordKey] = bad
        };
        var pointMap = new ModbusPointMap(G2ProBankPath, "simBms1", clusterCount: 1);

        var errors = BitWordProfileValidator.Validate(pointMap, profiles, SignalRoots);

        Assert.Contains(errors, e => e.Contains("NoSuchFault"));
    }

    [Fact]
    public void Validator_detects_bits_point_address_overlap()
    {
        var pointMap = new ModbusPointMap(G2ProBankPath, "simBms1", clusterCount: 1);
        var rackEntries = pointMap.RawMaps[1];
        var conflicting = rackEntries.First(e => e.ParamName == "rack9");
        conflicting.Address = 88;

        var errors = BitWordProfileValidator.Validate(pointMap, Profiles, SignalRoots);

        Assert.Contains(errors, e => e.Contains("rack10") && e.Contains("冲突"));
    }
}
