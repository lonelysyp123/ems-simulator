using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.Protocol;

[Collection("SimulatorHost")]
public class DieselGeneratorModbusTests : SimulatorHostTestBase
{
    private sealed class FakeDgPort : IDieselGeneratorPointPort
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public object? Read(string name) => Values.TryGetValue(name, out var value) ? value : null;
        public void Write(string name, object value) => Values[name] = value;
    }

    private sealed class FakeMvPort : IMvPointPort
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public object? Read(string name) => Values.TryGetValue(name, out var value) ? value : null;
        public void Write(string name, object value) => Values[name] = value;
    }

    private static ModbusPointMap LoadMap()
    {
        string path = Path.Combine(FindRepoRoot(), "pointmaps", "models", "dg", "standard", "dg.csv");
        Assert.True(File.Exists(path), path);
        return new ModbusPointMap(path, "simDg1");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("未找到仓库根目录");
    }

    private static EnergyStorageSystem CreateEss()
    {
        var cfg = new SimulatorConfig
        {
            DieselGenerator = new DieselGeneratorConfig
            {
                Name = "柴发1",
                StartDelaySec = 0,
                WarmupSec = 0,
                StartTimeoutSec = 5,
                SyncConfirmSec = 0,
                CooldownSec = 5,
                RampKwPerSec = 0
            }
        };
        var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.RegisterEss(ess);
        return ess;
    }

    private static void Step(EnergyStorageSystem ess, DateTime time, double seconds = 1)
    {
        var elapsed = TimeSpan.FromSeconds(seconds);
        ess.PlantEngine.Step(time, elapsed, elapsed);
    }

    [Fact]
    public void PointMap_HasThreeRequiredPointsAndMeteringFaultPoints()
    {
        var map = LoadMap();
        var status = Assert.Single(map.DataMaps.Where(e => e.ParamName == "StartStatus"));
        Assert.Equal(4, status.FunctionCode);
        Assert.Equal(0, status.Address);
        Assert.Equal("u16", status.Type);

        var start = Assert.Single(map.ControlMaps.Where(e => e.ParamName == "StartCommand"));
        Assert.Equal(6, start.FunctionCode);
        Assert.Equal(0, start.Address);
        var stop = Assert.Single(map.ControlMaps.Where(e => e.ParamName == "StopCommand"));
        Assert.Equal(6, stop.FunctionCode);
        Assert.Equal(1, stop.Address);

        Assert.Contains(map.DataMaps, e => e.ParamName == "AlarmWord" && e.FunctionCode == 4);
        Assert.Contains(map.DataMaps, e => e.ParamName == "ActivePowerKw" && e.Type == "float");
        Assert.Contains(map.DataMaps, e => e.ParamName == "ActiveEnergyKwh");
        Assert.Contains(map.DataMaps, e => e.ParamName == "LowOilPressure");
        Assert.Contains(map.DataMaps, e => e.ParamName == "FuelLow");
        Assert.Contains(map.DataMaps, e => e.ParamName == "IslandGridForming" && e.Address == 39);
        Assert.Contains(map.DataMaps, e => e.ParamName == "IslandReconnectReady" && e.Address == 54);
        Assert.Contains(map.DataMaps, e => e.ParamName == "GridRestoreElapsedSec" && e.Address == 59);
        Assert.All(map.ControlMaps, e => Assert.Equal(6, e.FunctionCode));
        Assert.Equal("dg", DeviceModelRegistry.FindTypeForFile("dg.csv", FindRepoRoot()));
    }

    [Fact]
    public void ProtocolPlan_AddsSimDg1OnlyWhenDieselConfigured()
    {
        var without = new SimulatorConfig();
        int baseline = ProtocolPortPlan.ExpectedListenCount(without);
        Assert.DoesNotContain(ProtocolPortPlan.BuildDefault(without).Entries, e => e.Type == ProtocolDeviceType.Dg);

        without.DieselGenerator = new DieselGeneratorConfig();
        var plan = ProtocolPortPlan.BuildDefault(without);
        var entry = Assert.Single(plan.Entries.Where(e => e.Type == ProtocolDeviceType.Dg));
        Assert.Equal("simDg1", entry.Name);
        Assert.Equal("dg.csv", entry.PointMapFile);
        Assert.Equal(2401, entry.DefaultPort);
        Assert.Equal(baseline + 1, ProtocolPortPlan.ExpectedListenCount(without));
    }

    [Fact]
    public void ModbusServer_EncodesAndReadsDgPointsWithoutDataExchangeBinding()
    {
        string path = Path.Combine(FindRepoRoot(), "pointmaps", "models", "dg", "standard", "dg.csv");
        var server = new ModbusSimServer(path, 25601, "simDg1");
        Assert.True(server.Start(1), "simDg1 测试从站启动失败");
        try
        {
            server.SetDataStoreByMesurePointName("StartCommand", (ushort)1);
            server.SetDataStoreByMesurePointName("ActivePowerKw", 123.5f);
            server.SetDataStoreByMesurePointName("AlarmWord", (ushort)0x0042);

            Assert.Equal(1d, Convert.ToDouble(server.ReadLivePoint("StartCommand")));
            Assert.Equal(123.5d, Convert.ToDouble(server.ReadLivePoint("ActivePowerKw")), 3);
            Assert.Equal(0x42, Convert.ToDouble(server.ReadLivePoint("AlarmWord")));
        }
        finally
        {
            server.Stop();
        }
    }

    [Fact]
    public void PulseCommands_StartAutoResetAndPublishStatusTelemetry()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var port = new FakeDgPort();
        var runtime = new DieselGeneratorModbusRuntime();
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        runtime.RunCycle(port);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartStatus"]));

        port.Values["StartCommand"] = 1d;
        runtime.RunCycle(port);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartCommand"]));
        Assert.Equal(DieselGeneratorRunState.Starting, dg.GetSnapshot().RunState);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartStatus"]));

        Step(ess, time = time.AddSeconds(1));
        runtime.RunCycle(port);
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);
        Assert.Equal(1, Convert.ToDouble(port.Values["StartStatus"]));
        Assert.True(port.Values.ContainsKey("ActivePowerKw"));
        Assert.True(port.Values.ContainsKey("ApparentPowerKva"));
        Assert.True(port.Values.ContainsKey("ActiveEnergyKwh"));
        Assert.True(port.Values.ContainsKey("OutputVoltageV"));
        Assert.True(port.Values.ContainsKey("RunningHours"));
        Assert.True(port.Values.ContainsKey("IslandGridForming"));
        Assert.True(port.Values.ContainsKey("IslandServedActivePowerKw"));
        Assert.True(port.Values.ContainsKey("IslandReconnectReady"));
        Assert.Equal(0, Convert.ToDouble(port.Values["LowOilPressure"]));

        port.Values["StopCommand"] = 1d;
        runtime.RunCycle(port);
        Assert.Equal(0, Convert.ToDouble(port.Values["StopCommand"]));
        Assert.Equal(DieselGeneratorRunState.Cooling, dg.GetSnapshot().RunState);

        Step(ess, time = time.AddSeconds(5), 5);
        Step(ess, time = time.AddSeconds(1));
        runtime.RunCycle(port);
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartStatus"]));
    }

    [Fact]
    public void PulseCommands_StopWinsWhenBothWritten_InvalidValueOnlyResets()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var port = new FakeDgPort();
        var runtime = new DieselGeneratorModbusRuntime();
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        port.Values["StartCommand"] = 2d;
        runtime.RunCycle(port);
        Assert.Equal(DieselGeneratorRunState.Stopped, dg.GetSnapshot().RunState);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartCommand"]));

        port.Values["StartCommand"] = 1d;
        runtime.RunCycle(port);
        Step(ess, time = time.AddSeconds(1));
        Assert.Equal(DieselGeneratorRunState.Ready, dg.GetSnapshot().RunState);

        port.Values["StartCommand"] = 1d;
        port.Values["StopCommand"] = 1d;
        runtime.RunCycle(port);
        Assert.Equal(DieselGeneratorRunState.Cooling, dg.GetSnapshot().RunState);
        Assert.Equal(0, Convert.ToDouble(port.Values["StartCommand"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["StopCommand"]));
    }

    [Fact]
    public void MvIoFeedback_DGSignMirrorsStartStatus()
    {
        using var ess = CreateEss();
        var dg = ess.DieselGenerator!;
        var mvPort = new FakeMvPort();
        var breakers = new List<MvBreakerEndpoint>
        {
            new() { NodeId = "main", Role = MvBreakerRole.Main, Label = "主断" }
        };
        var mvRuntime = new MvBreakerRuntime();
        var time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(dg.TryStart(out _));
        Step(ess, time = time.AddSeconds(1));
        mvRuntime.RunCycle(breakers, _ => mvPort);
        Assert.Equal(1d, Convert.ToDouble(mvPort.Values["DGSign"]));

        Assert.True(dg.TryStop(out _));
        mvRuntime.RunCycle(breakers, _ => mvPort);
        Assert.Equal(1d, Convert.ToDouble(mvPort.Values["DGSign"]));

        Step(ess, time = time.AddSeconds(5), 5);
        mvRuntime.RunCycle(breakers, _ => mvPort);
        Assert.Equal(0d, Convert.ToDouble(mvPort.Values["DGSign"]));
    }
}
