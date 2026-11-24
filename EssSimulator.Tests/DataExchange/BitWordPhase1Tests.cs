using EssSimulator.DataExchange.Adapters;
using EssSimulator.DataExchange.Catalog;
using EssSimulator.DataExchange.Pipeline;
using EssSimulator.DataExchange.Plugins;
using EssSimulator.EssDeviceSimModel.Bms;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.DataExchange;

/// <summary>阶段 1：通用 model=bits / word-profiles.json 的最小回归。</summary>
public class BitWordPhase1Tests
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

    private sealed class FakeSimulationAdapter : ISimulationDataAdapter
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

    private sealed class FakeModbusAdapter : IModbusRegisterAdapter
    {
        public Dictionary<string, object> Registers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void WriteDefaults(IReadOnlyDictionary<string, object> defaults) => WritePoints(defaults);

        public void WritePoints(IReadOnlyDictionary<string, object> values, byte? slaveId = null, bool applyScale = true)
        {
            foreach (var pair in values)
                Registers[pair.Key] = pair.Value;
        }

        public Dictionary<string, object> ReadAllControlRaw(IReadOnlyList<string> paramNames, byte? slaveId = null) => new();

        public object? ReadParsedPoint(string paramName, byte? slaveId = null) =>
            Registers.TryGetValue(paramName, out var value) ? value : null;
    }

    private static BitWordProfile Profile(string key, int width, params (int Bit, string Signal)[] bits) => new()
    {
        WordKey = key,
        Width = width,
        Bits = bits.ToDictionary(
            b => b.Bit.ToString(),
            b => new BitWordSignal { Signal = b.Signal })
    };

    [Fact]
    public void Plugin_composes_full_16_bit_word_and_partial_8_bit_word()
    {
        var full = Profile("Full16", 16, Enumerable.Range(0, 16).Select(i => (i, $"S{i}")).ToArray());
        var partial = Profile("Partial8", 16, Enumerable.Range(0, 8).Select(i => (i, $"P{i}")).ToArray());
        var profiles = new Dictionary<string, BitWordProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [full.WordKey] = full,
            [partial.WordKey] = partial
        };
        var sim = new FakeSimulationAdapter();
        var plugin = new BitWordPlugin(profiles);

        foreach (var i in Enumerable.Range(0, 16))
            sim.Values[$"dev.S{i}"] = true;
        Assert.Equal(0xFFFF, plugin.Compute("Full16", "dev", sim));

        foreach (var i in Enumerable.Range(0, 8))
            sim.Values[$"dev.P{i}"] = true;
        Assert.Equal(0x00FF, plugin.Compute("Partial8", "dev", sim));
        Assert.Null(plugin.Compute("Unknown", "dev", sim));
    }

    [Fact]
    public void Plugin_supports_remapped_bits_and_active_low()
    {
        var profile = Profile("Remap", 16, (0, "InsulationAlarm"), (3, "OvervoltageFault"));
        profile.Bits["0"].ActiveLow = true;
        var plugin = new BitWordPlugin(new Dictionary<string, BitWordProfile>
        {
            [profile.WordKey] = profile
        });
        var sim = new FakeSimulationAdapter
        {
            Values =
            {
                ["dev.InsulationAlarm"] = false,
                ["dev.OvervoltageFault"] = true
            }
        };

        Assert.Equal(0b1001, plugin.Compute("Remap", "dev", sim));
    }

    [Fact]
    public void ProfileCatalog_loads_g2_pro_word_definitions()
    {
        var profiles = BitWordProfileCatalog.Load(FindRepoRoot());

        Assert.True(profiles.ContainsKey("G2Pro.RackFaultSummary1"));
        Assert.True(profiles.ContainsKey("G2Pro.RackFaultSummary2"));
        Assert.Equal(16, profiles["G2Pro.RackFaultSummary1"].Width);
        Assert.Equal(16, profiles["G2Pro.RackFaultSummary2"].Width);
        Assert.Equal(16, profiles["G2Pro.RackFaultSummary1"].Bits.Count);
        Assert.Equal(7, profiles["G2Pro.RackFaultSummary2"].Bits.Count);
    }

    [Fact]
    public void G2Pro_rack_fault_words_are_compiled_as_rack_plugin_points()
    {
        string bankPath = Path.Combine(FindRepoRoot(), "pointmaps", "models", "bms", "g2_pro", "bms_bank.csv");
        var pointMap = new ModbusPointMap(bankPath, "simBms1", clusterCount: 1);
        var catalog = PointCatalogLoader.FromPointMap(pointMap, "simBms1");

        var fault1 = catalog.RackPluginPoints.Single(p => p.ParamName == "rack10");
        Assert.Equal("G2Pro.RackFaultSummary1", fault1.WordKey);
        Assert.Equal(
            "bms1.BatteryStacks[0].Cluseter[0].Alarms",
            fault1.ResolveDeviceRoot(0));
        Assert.DoesNotContain(catalog.RackTelemetryPoints, p => p.ParamName == "rack10");
        Assert.DoesNotContain(catalog.RackControlPoints, p => p.ParamName == "rack10");
    }

    [Fact]
    public void G2Pro_rack_fault_word_matches_legacy_summary_property()
    {
        var profile = BitWordProfileCatalog.Load(FindRepoRoot())["G2Pro.RackFaultSummary1"];
        var alarms = new ClusterAlarms();
        var sim = new FakeSimulationAdapter();
        var plugin = new BitWordPlugin(new Dictionary<string, BitWordProfile>
        {
            [profile.WordKey] = profile
        });

        foreach (var (bitKey, signal) in profile.Bits)
        {
            var prop = typeof(ClusterAlarms).GetProperty(signal.Signal);
            Assert.NotNull(prop);
            prop!.SetValue(alarms, true);
            sim.Values[$"dev.{signal.Signal}"] = true;
        }

        Assert.Equal(alarms.RackFaultSummary1, Convert.ToInt32(plugin.Compute(profile.WordKey, "dev", sim)));
    }

    [Fact]
    public void RackPipeline_writes_bit_word_to_rack_slave()
    {
        var profile = Profile("RackWord", 16, (0, "A"), (1, "B"));
        var registry = new TelemetryPluginRegistry();
        registry.Register(new BitWordPlugin(new Dictionary<string, BitWordProfile>
        {
            [profile.WordKey] = profile
        }));

        var sim = new FakeSimulationAdapter
        {
            Values =
            {
                ["bms1.Stack.Cluseter[0].Alarms.A"] = true,
                ["bms1.Stack.Cluseter[0].Alarms.B"] = false
            }
        };
        var modbus = new FakeModbusAdapter();
        var binding = new RackPluginPointBinding
        {
            Entry = new MapEntry
            {
                FunctionCode = 4,
                Address = 88,
                Type = "u16",
                Size = 16,
                ParamName = "rack10",
                Scale = 1
            },
            ParamName = "rack10",
            WordKey = "RackWord",
            DeviceRootTemplate = "bms1.Stack.Cluseter[rackId].Alarms"
        };

        var pipeline = new RackTelemetryPipeline(
            Array.Empty<RackPointBinding>(),
            sim,
            modbus,
            clusterCount: 1,
            baseSlaveId: 1,
            pluginPoints: new[] { binding },
            plugins: registry);

        pipeline.RunOnce();

        Assert.Equal(1, Convert.ToInt32(modbus.Registers["rack10"]));
    }
}
