using EssSimulator.DataExchange.Adapters;
using EssSimulator.DataExchange.Plugins;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

/// <summary>阶段 2：型号 model.json 引用 Profile，以及 Trina 字表改为 Profile。</summary>
public class BitWordPhase2Tests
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

    private sealed class FakeSimulation : ISimulationDataAdapter
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public object? Read(string fullBindingPath) =>
            Values.TryGetValue(fullBindingPath, out var value) ? value : null;

        public bool Write(string fullBindingPath, object value)
        {
            Values[fullBindingPath] = value;
            return true;
        }
    }

    [Fact]
    public void Model_json_declares_word_profiles_for_g2_pro_and_emu_standard()
    {
        var types = DeviceModelRegistry.ListTypes(FindRepoRoot());
        var g2 = types.Single(t => t.Id == "bms").Models.Single(m => m.Id == "g2_pro");
        var emu = types.Single(t => t.Id == "emu").Models.Single(m => m.Id == "standard");

        Assert.Equal("word-profiles.json", g2.WordProfiles);
        Assert.Equal("word-profiles.json", emu.WordProfiles);
    }

    [Fact]
    public void Catalog_loads_referenced_bms_and_trina_profiles()
    {
        var profiles = BitWordProfileCatalog.Load(FindRepoRoot());

        Assert.Contains("G2Pro.RackFaultSummary1", profiles.Keys);
        Assert.Contains("G2Pro.RackFaultSummary2", profiles.Keys);
        Assert.Contains("ModuleWarningWord1", profiles.Keys);
        Assert.Contains("ModuleWarningWord2", profiles.Keys);
        Assert.Equal(8, profiles["ModuleWarningWord1"].Bits.Count);
        Assert.Equal(4, profiles["ModuleWarningWord2"].Bits.Count);
    }

    [Fact]
    public void Trina_plugin_uses_profile_word_definitions()
    {
        var profiles = BitWordProfileCatalog.Load(FindRepoRoot());
        var plugin = new TrinaEmuFaultWordPlugin(profiles);
        var sim = new FakeSimulation();
        sim.Values["emu1.PcsList[0].InsulationAlarm"] = true;
        sim.Values["emu1.PcsList[0].DcSurgeProtectorAbnormal"] = true;

        Assert.True(plugin.CanHandle("ModuleWarningWord1"));
        Assert.Equal((1 << 0) | (1 << 1) | (1 << 10),
            Convert.ToInt32(plugin.Compute("ModuleWarningWord1", "emu1.PcsList[0]", sim)));
    }
}
