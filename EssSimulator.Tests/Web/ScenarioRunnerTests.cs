using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.Web.Scenarios;

namespace EssSimulator.Tests.Web;

/// <summary>
/// 场景运行器：按墙钟×倍速推进，把曲线值下发给负载、全站光伏与热网络；播完停在末值。
/// 用真实 EnergyStorageSystem + 假时钟，验证落到模型上的值。
/// </summary>
public class ScenarioRunnerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EnergyStorageSystem CreateEss() => new(
        new SimulatorConfig
        {
            Devices = { new EssUnitConfig() },
            PvUnits = { new PvUnitRuntimeConfig { Name = "光伏单元-1", InverterCount = 1 } }
        },
        new PcsPhysicalConfig { AcVoltageNominal = 690 },
        new TransformerConfig(),
        new UnitTransformerConfig(),
        new LoadConfig(),
        new PccConfig(),
        new MeterConfig());

    private static ScenarioCurve Curve(params (double T, double V)[] points)
    {
        var curve = new ScenarioCurve();
        foreach (var (t, v) in points)
            curve.Points.Add(new ScenarioCurvePoint { TimeSeconds = t, Value = v });
        return curve;
    }

    private static ScenarioDefinition FullScenario() => new()
    {
        Id = "s1",
        Name = "晴天",
        Speed = 1,
        LoadActiveKw = Curve((0, -100), (60, -400)),
        LoadReactiveKvar = Curve((0, 0), (60, -60)),
        IrradianceWm2 = Curve((0, 0), (60, 1000)),
        TemperatureC = Curve((0, 20), (60, 40))
    };

    [Fact]
    public void Tick_AppliesInitialValuesToLoadPvAndThermal()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);

        runner.Start(FullScenario());
        runner.Tick(ess);

        Assert.Equal(-100, ess._loadDevice.ActivePowerSetpointKw, 6);
        Assert.Equal(0, ess._loadDevice.ReactivePowerSetpointKvar, 6);

        var pv = ess.PvUnits[0];
        Assert.Equal(0, pv.ArrayA.PlaneOfArrayWm2, 3);
        Assert.Equal(20, pv.ArrayA.AmbientTemperatureC, 3);
        Assert.Equal(20, pv.ArrayB.AmbientTemperatureC, 3);

        Assert.Equal(20, ess.Thermal.OutdoorOverrideCelsius!.Value, 6);
        ess.Thermal.Step(now, TimeSpan.FromSeconds(1));
        Assert.Equal(20, ess.Thermal.OutdoorCelsius, 3);

        var status = runner.GetStatus();
        Assert.True(status.Running);
        Assert.False(status.Completed);
        Assert.Equal("s1", status.ScenarioId);
        Assert.Equal(60, status.DurationSeconds);
        Assert.Equal(-100, status.LoadActiveKw!.Value, 6);
        Assert.Equal(0, status.IrradianceWm2!.Value, 6);
    }

    [Fact]
    public void Tick_InterpolatesAlongCurves()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        runner.Start(FullScenario());

        now = T0.AddSeconds(30);
        runner.Tick(ess);

        Assert.Equal(-250, ess._loadDevice.ActivePowerSetpointKw, 3);
        Assert.Equal(-30, ess._loadDevice.ReactivePowerSetpointKvar, 3);

        var pv = ess.PvUnits[0];
        Assert.Equal(500, pv.ArrayA.PlaneOfArrayWm2, 3);
        Assert.Equal(500, pv.ArrayB.PlaneOfArrayWm2, 3);
        Assert.Equal(30, pv.ArrayA.AmbientTemperatureC, 3);

        Assert.Equal(30, runner.GetStatus().ScenarioTimeSeconds, 3);
    }

    [Fact]
    public void SpeedOverride_CompressesScenarioTime()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);

        runner.Start(FullScenario(), speedOverride: 60);
        now = T0.AddSeconds(0.5);   // 墙钟 0.5 s × 60 = 场景 30 s
        runner.Tick(ess);

        Assert.Equal(30, runner.GetStatus().ScenarioTimeSeconds, 3);
        Assert.Equal(-250, ess._loadDevice.ActivePowerSetpointKw, 3);
        Assert.Equal(60, runner.GetStatus().Speed);
    }

    [Fact]
    public void Completed_HoldsLastValue_AndStopsTicking()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        runner.Start(FullScenario());

        now = T0.AddSeconds(600);    // 远超 60 s 时长
        runner.Tick(ess);

        var status = runner.GetStatus();
        Assert.False(status.Running);
        Assert.True(status.Completed);
        Assert.Equal(60, status.ScenarioTimeSeconds);

        Assert.Equal(-400, ess._loadDevice.ActivePowerSetpointKw, 6);
        Assert.Equal(-60, ess._loadDevice.ReactivePowerSetpointKvar, 6);
        Assert.Equal(1000, ess.PvUnits[0].ArrayA.PlaneOfArrayWm2, 3);
        Assert.Equal(40, ess.PvUnits[0].ArrayA.AmbientTemperatureC, 3);
        Assert.Equal(40, ess.Thermal.OutdoorOverrideCelsius!.Value, 6);

        // 播完后再推进：值不再变化
        now = T0.AddSeconds(1200);
        runner.Tick(ess);
        Assert.Equal(-400, ess._loadDevice.ActivePowerSetpointKw, 6);
        Assert.Equal(60, runner.GetStatus().ScenarioTimeSeconds);
    }

    [Fact]
    public void Stop_HoldsCurrentValues()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        runner.Start(FullScenario());

        now = T0.AddSeconds(30);
        runner.Tick(ess);
        runner.Stop();

        var status = runner.GetStatus();
        Assert.False(status.Running);
        Assert.False(status.Completed);
        Assert.Null(status.ScenarioId);

        now = T0.AddSeconds(90);
        runner.Tick(ess);
        Assert.Equal(-250, ess._loadDevice.ActivePowerSetpointKw, 3);
        Assert.Equal(500, ess.PvUnits[0].ArrayA.PlaneOfArrayWm2, 3);
        Assert.Equal(30, ess.Thermal.OutdoorOverrideCelsius!.Value, 6);
    }

    [Fact]
    public void EmptyCurve_LeavesThatQuantityUntouched()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);

        ess.SetLoadCharacteristic("activePower", -777);
        ess.SetLoadCharacteristic("reactivePower", 88);
        ess.ApplyPvClimate(650, 12);

        var scenario = new ScenarioDefinition
        {
            Name = "只管温度",
            TemperatureC = Curve((0, 35), (60, 35))
        };
        runner.Start(scenario);
        now = T0.AddSeconds(10);
        runner.Tick(ess);

        // 负载与辐照没有曲线：保持原值；温度曲线同时作用于光伏方阵与储能舱
        Assert.Equal(-777, ess._loadDevice.ActivePowerSetpointKw, 6);
        Assert.Equal(88, ess._loadDevice.ReactivePowerSetpointKvar, 6);
        Assert.Equal(650, ess.PvUnits[0].ArrayA.PlaneOfArrayWm2, 3);
        Assert.Equal(35, ess.PvUnits[0].ArrayA.AmbientTemperatureC, 3);
        Assert.Equal(35, ess.Thermal.OutdoorOverrideCelsius!.Value, 6);

        var status = runner.GetStatus();
        Assert.Null(status.LoadActiveKw);
        Assert.Null(status.IrradianceWm2);
        Assert.Equal(35, status.TemperatureC!.Value, 6);
    }

    [Fact]
    public void LoadDeadband_SkipsSubThresholdChanges_ButFinalValueIsExact()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);

        // 60 s 内只变 0.4 kW：全程变化都低于死区，爬坡途中不下发
        var scenario = new ScenarioDefinition
        {
            Name = "慢爬坡",
            LoadActiveKw = Curve((0, -100), (60, -100.4))
        };
        runner.Start(scenario);
        runner.Tick(ess);
        Assert.Equal(-100, ess._loadDevice.ActivePowerSetpointKw, 6);

        now = T0.AddSeconds(30);
        runner.Tick(ess);
        Assert.Equal(-100, ess._loadDevice.ActivePowerSetpointKw, 6);

        now = T0.AddSeconds(60);
        runner.Tick(ess);
        Assert.Equal(-100.4, ess._loadDevice.ActivePowerSetpointKw, 6);
        Assert.True(runner.GetStatus().Completed);
    }

    [Fact]
    public void Start_InvalidScenario_Throws_AndKeepsPreviousRun()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        runner.Start(FullScenario());

        var bad = new ScenarioDefinition { Name = "坏", LoadActiveKw = Curve((0, 50)) };

        Assert.Throws<ArgumentException>(() => runner.Start(bad));
        Assert.Throws<ArgumentException>(() => runner.Start(FullScenario(), speedOverride: 0));
        Assert.True(runner.GetStatus().Running);
        Assert.Equal("s1", runner.GetStatus().ScenarioId);
    }

    [Fact]
    public void Start_SnapshotsScenario_LaterEditsDoNotLeakIntoRun()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        var scenario = FullScenario();
        runner.Start(scenario);

        scenario.LoadActiveKw.Points[0].Value = -999;
        runner.Tick(ess);

        Assert.Equal(-100, ess._loadDevice.ActivePowerSetpointKw, 6);
    }

    [Fact]
    public void Tick_WithoutStart_DoesNothing()
    {
        using var ess = CreateEss();
        var runner = new ScenarioRunner(() => T0);
        double before = ess._loadDevice.ActivePowerSetpointKw;

        runner.Tick(ess);

        Assert.Equal(before, ess._loadDevice.ActivePowerSetpointKw);
        Assert.False(runner.GetStatus().Running);
        Assert.Null(ess.Thermal.OutdoorOverrideCelsius);
    }

    [Fact]
    public void AfterPlantStep_DrivesSameAsTick()
    {
        using var ess = CreateEss();
        var now = T0;
        var runner = new ScenarioRunner(() => now);
        runner.Start(FullScenario());

        now = T0.AddSeconds(15);
        ((EssSimulator.EssDeviceSimModel.IAfterPlantStep)runner).AfterPlantStep(ess, now, TimeSpan.FromMilliseconds(100));

        Assert.Equal(-175, ess._loadDevice.ActivePowerSetpointKw, 3);
        Assert.Equal(15, runner.GetStatus().ScenarioTimeSeconds, 3);
    }
}
