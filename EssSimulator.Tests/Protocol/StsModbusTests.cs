using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.Protocol.Modbus;

namespace EssSimulator.Tests.Protocol;

[Collection("SimulatorHost")]
public class StsModbusTests : SimulatorHostTestBase
{
    private sealed class FakeStsPort : IStsPointPort
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public object? Read(string name) => Values.TryGetValue(name, out var value) ? value : null;
        public void Write(string name, object value) => Values[name] = value;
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

    private static SimulatorConfig CreateConfig()
    {
        return new SimulatorConfig
        {
            Devices = { new EssUnitConfig(), new EssUnitConfig() },
            StsBranches =
            {
                new StsBranchRuntimeConfig
                {
                    Id = "sts1",
                    SourceABusId = RuntimeBusIds.Unit690(0),
                    SourceBBusId = RuntimeBusIds.Unit690(1),
                    ProtectedLoadActivePowerKw = 100,
                    Device = new StsDeviceConfig
                    {
                        VoltageProfileId = StsVoltageProfileCatalog.Lv690Id,
                        RatedCurrentA = 500,
                        RatedConductionLossKw = 5
                    }
                }
            }
        };
    }

    private static EnergyStorageSystem CreateEss()
    {
        var cfg = CreateConfig();
        var ess = new EnergyStorageSystem(
            cfg,
            new PcsPhysicalConfig(),
            new TransformerConfig(),
            new UnitTransformerConfig(),
            new LoadConfig(),
            new PccConfig(),
            new MeterConfig());
        SimulatorHost.Instance.Register("ess", ess);
        return ess;
    }

    private static StsDevice DeviceOnA(EnergyStorageSystem ess)
    {
        ess.RadialGraph.UnitBuses690[0].LineVoltageV = 690;
        ess.RadialGraph.UnitBuses690[0].FrequencyHz = 50;
        ess.RadialGraph.UnitBuses690[1].LineVoltageV = 675;
        ess.RadialGraph.UnitBuses690[1].FrequencyHz = 49.8;
        ess.RegisterStsSourceBAcceptance("sts1", () => true);
        var device = ess.StsBranches[0].Device;
        ess.RadialGraph.StepStsBranches(
            new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromSeconds(1));
        return device;
    }

    [Fact]
    public void PointMap_HasReadonlyTelemetryAndPulseCommands_WithUniqueAddresses()
    {
        string path = Path.Combine(FindRepoRoot(), "pointmaps", "models", "sts", "standard", "sts.csv");
        Assert.True(File.Exists(path), path);
        var map = new ModbusPointMap(path, "simSts1");

        Assert.Equal("sts", DeviceModelRegistry.FindTypeForFile("sts.csv", FindRepoRoot()));
        Assert.All(map.DataMaps, e => Assert.Equal(4, e.FunctionCode));
        Assert.All(map.ControlMaps, e => Assert.Equal(6, e.FunctionCode));
        Assert.Equal(map.RawMaps[0].Length, map.DataMaps.Count + map.ControlMaps.Count);
        foreach (var block in map.RawMaps[0].GroupBy(e => e.FunctionCode))
        {
            Assert.Equal(block.Count(), block.Select(e => e.Address).Distinct().Count());
        }

        Assert.Contains(map.DataMaps, e => e.ParamName == "RunState" && e.Address == 0 && e.Type == "u16");
        Assert.Contains(map.DataMaps, e => e.ParamName == "ActiveSource" && e.Address == 1);
        Assert.Contains(map.DataMaps, e => e.ParamName == "SourceBCanAcceptLoad" && e.Address == 12);
        Assert.Contains(map.DataMaps, e => e.ParamName == "OutputVoltageV" && e.Address == 14 && e.Type == "float");
        Assert.Contains(map.DataMaps, e => e.ParamName == "UnservedActivePowerKw" && e.Address == 28);
        Assert.Contains(map.DataMaps, e => e.ParamName == "SourceBFrequencyHz" && e.Address == 36);
        Assert.Contains(map.ControlMaps, e => e.ParamName == "TripCommand" && e.Address == 0);
        Assert.Contains(map.ControlMaps, e => e.ParamName == "TransferACommand" && e.Address == 3);
        Assert.Contains(map.ControlMaps, e => e.ParamName == "TransferBCommand" && e.Address == 4);
        Assert.Contains(map.ControlMaps, e => e.ParamName == "AutoTransferDisableCommand" && e.Address == 6);
        Assert.Contains(map.ControlMaps, e => e.ParamName == "AutoRetransferDisableCommand" && e.Address == 8);
    }

    [Fact]
    public void ProtocolPlan_AddsOneSlavePerStsBranch_AndCountsListeners()
    {
        var cfg = new SimulatorConfig();
        int baseline = ProtocolPortPlan.ExpectedListenCount(cfg);
        Assert.DoesNotContain(ProtocolPortPlan.BuildDefault(cfg).Entries, e => e.Type == ProtocolDeviceType.Sts);

        cfg.StsBranches.Add(new StsBranchRuntimeConfig { Id = "sts1" });
        cfg.StsBranches.Add(new StsBranchRuntimeConfig { Id = "sts2" });
        var plan = ProtocolPortPlan.BuildDefault(cfg);
        var entries = plan.Entries.Where(e => e.Type == ProtocolDeviceType.Sts).ToArray();

        Assert.Equal(2, entries.Length);
        Assert.Equal("simSts1", entries[0].Name);
        Assert.Equal("sts.csv", entries[0].PointMapFile);
        Assert.Equal(2501, entries[0].DefaultPort);
        Assert.Equal("simSts2", entries[1].Name);
        Assert.Equal(2502, entries[1].DefaultPort);
        Assert.Equal(baseline + 2, ProtocolPortPlan.ExpectedListenCount(cfg));
    }

    [Fact]
    public void Runtime_WritesActualSelectionAndConsumesPulseCommandsThroughFacade()
    {
        using var ess = CreateEss();
        var device = DeviceOnA(ess);
        Assert.Equal(StsRunState.OnA, device.GetSnapshot().RunState);
        var port = new FakeStsPort();
        var runtime = new StsModbusRuntime();

        runtime.RunCycle("sts1", port);
        Assert.Equal(1, Convert.ToDouble(port.Values["RunState"]));
        Assert.Equal(1, Convert.ToDouble(port.Values["ActiveSource"]));
        Assert.Equal(1, Convert.ToDouble(port.Values["SourceAQualified"]));
        Assert.Equal(1, Convert.ToDouble(port.Values["SourceACanAcceptLoad"]));
        Assert.Equal(1, Convert.ToDouble(port.Values["SourceBCanAcceptLoad"]));
        Assert.Equal(100d, Convert.ToDouble(port.Values["OutputActivePowerKw"]), 3);
        Assert.True(Convert.ToDouble(port.Values["LossKw"]) > 0);

        // B 路转电请求经门面受理后，STS 立即断开并等待 B；不是直接把 ActiveSource 回显为 B。
        port.Values["TransferBCommand"] = 1d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(0d, Convert.ToDouble(port.Values["TransferBCommand"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["RunState"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["ActiveSource"]));
        Assert.Equal(2, Convert.ToDouble(port.Values["PendingSource"]));
        Assert.Equal(2, Convert.ToDouble(port.Values["PreferredSource"]));

        ess.RadialGraph.StepStsBranches(
            new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc).AddSeconds(1),
            TimeSpan.FromSeconds(1));
        runtime.RunCycle("sts1", port);
        Assert.Equal(2, Convert.ToDouble(port.Values["RunState"]));
        Assert.Equal(2, Convert.ToDouble(port.Values["ActiveSource"]));
        Assert.Equal(675d, Convert.ToDouble(port.Values["OutputVoltageV"]), 2);
        Assert.Equal(49.8d, Convert.ToDouble(port.Values["OutputFrequencyHz"]), 2);
        Assert.Equal(1, Convert.ToDouble(port.Values["TransferCount"]));

        port.Values["AutoTransferDisableCommand"] = 1d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(0d, Convert.ToDouble(port.Values["AutoTransferDisableCommand"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["AutoTransferEnabled"]));
        port.Values["AutoTransferEnableCommand"] = 1d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(1, Convert.ToDouble(port.Values["AutoTransferEnabled"]));

        // 非 1 值不触发动作但必须复位；多命令同时为 1 时按固定优先级只执行 Trip。
        port.Values["OpenCommand"] = 2d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(0d, Convert.ToDouble(port.Values["OpenCommand"]));
        Assert.Equal(2, Convert.ToDouble(port.Values["RunState"]));

        port.Values["TransferACommand"] = 1d;
        port.Values["TripCommand"] = 1d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(0d, Convert.ToDouble(port.Values["TripCommand"]));
        Assert.Equal(0d, Convert.ToDouble(port.Values["TransferACommand"]));
        Assert.Equal(3, Convert.ToDouble(port.Values["RunState"]));
        Assert.Equal(2, Convert.ToDouble(port.Values["AlarmWord"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["ActiveSource"]));

        port.Values["ResetCommand"] = 1d;
        runtime.RunCycle("sts1", port);
        Assert.Equal(0, Convert.ToDouble(port.Values["RunState"]));
        Assert.Equal(1, Convert.ToDouble(port.Values["HoldOpen"]));
        Assert.Equal(0, Convert.ToDouble(port.Values["AlarmWord"]));
    }

    [Fact]
    public void Runtime_WithoutRegisteredBranchOrPort_DoesNothingAndDoesNotThrow()
    {
        var runtime = new StsModbusRuntime();
        runtime.RunCycle("missing", null);
        var port = new FakeStsPort();
        runtime.RunCycle("missing", port);
        Assert.Empty(port.Values);
    }
}
