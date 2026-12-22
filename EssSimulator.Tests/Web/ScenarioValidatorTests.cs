using EssSimulator.Web.Scenarios;

namespace EssSimulator.Tests.Web;

/// <summary>场景归一化与校验：排序、重名时间、量程、倍速。</summary>
public class ScenarioValidatorTests
{
    private static ScenarioCurve Curve(params (double T, double V)[] points)
    {
        var curve = new ScenarioCurve();
        foreach (var (t, v) in points)
            curve.Points.Add(new ScenarioCurvePoint { TimeSeconds = t, Value = v });
        return curve;
    }

    private static ScenarioDefinition Valid() => new()
    {
        Name = " 晴天  ",
        Description = "  说明  ",
        Speed = 1,
        LoadActiveKw = Curve((0, -100), (60, -400))
    };

    [Fact]
    public void ValidScenario_Passes_AndTrimsText()
    {
        var scenario = Valid();

        var errors = ScenarioValidator.NormalizeAndValidate(scenario);

        Assert.Empty(errors);
        Assert.Equal("晴天", scenario.Name);
        Assert.Equal("说明", scenario.Description);
    }

    [Fact]
    public void Points_OutOfOrder_AreRejected_AndNotReordered()
    {
        var scenario = Valid();
        scenario.LoadActiveKw = Curve((0, -100), (60, -400), (30, -250));

        var errors = ScenarioValidator.NormalizeAndValidate(scenario);

        var orderError = Assert.Single(errors, e => e.Contains("没有按先后顺序排列"));
        Assert.Contains("第 3 个点（00:00:30）", orderError);
        Assert.Contains("第 2 个点（00:01:00）", orderError);
        // 乱序的点原样保留：存盘顺序必须和录入顺序一致
        Assert.Equal(new[] { 0d, 60d, 30d }, scenario.LoadActiveKw.Points.Select(p => p.TimeSeconds));
    }

    [Fact]
    public void Points_OutOfOrder_ReportsFirstOffendingCurve()
    {
        var scenario = Valid();
        scenario.IrradianceWm2 = Curve((0, 0), (120, 800), (60, 500));
        scenario.TemperatureC = Curve((0, 20), (10, 30), (5, 25));

        var errors = ScenarioValidator.NormalizeAndValidate(scenario);

        Assert.Contains(errors, e => e.StartsWith("光照曲线的时间没有按先后顺序排列"));
        Assert.Contains(errors, e => e.StartsWith("温度曲线的时间没有按先后顺序排列"));
    }

    [Fact]
    public void Points_ValidOrder_IsPreserved()
    {
        var scenario = Valid();
        scenario.LoadActiveKw = Curve((0, -100), (30, -250), (60, -400));

        Assert.Empty(ScenarioValidator.NormalizeAndValidate(scenario));
        Assert.Equal(new[] { 0d, 30d, 60d }, scenario.LoadActiveKw.Points.Select(p => p.TimeSeconds));
    }

    [Fact]
    public void EmptyName_IsRejected()
    {
        var scenario = Valid();
        scenario.Name = "   ";

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("名称"));
    }

    [Fact]
    public void NoCurves_IsRejected()
    {
        var scenario = new ScenarioDefinition { Name = "空场景" };

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("至少需要一条曲线"));
    }

    [Fact]
    public void DuplicateTime_IsRejected()
    {
        var scenario = Valid();
        scenario.IrradianceWm2 = Curve((0, 0), (30, 500), (30, 600));

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("重复的时间点"));
    }

    [Fact]
    public void PositiveLoadActive_IsRejected()
    {
        var scenario = Valid();
        scenario.LoadActiveKw = Curve((0, 100));

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("负载有功"));
    }

    [Fact]
    public void IrradianceOutOfRange_IsRejected()
    {
        var scenario = Valid();
        scenario.IrradianceWm2 = Curve((0, 1200));

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("光照"));
    }

    [Fact]
    public void TemperatureOutOfRange_IsRejected()
    {
        var scenario = Valid();
        scenario.TemperatureC = Curve((0, 25), (60, -60));

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("温度"));
    }

    [Fact]
    public void NonFiniteAndNegativeTime_AreRejected()
    {
        var nan = Valid();
        nan.LoadActiveKw = Curve((0, double.NaN));
        Assert.NotEmpty(ScenarioValidator.NormalizeAndValidate(nan));

        var negative = Valid();
        negative.LoadActiveKw = Curve((-1, -100));
        Assert.NotEmpty(ScenarioValidator.NormalizeAndValidate(negative));

        var infinite = Valid();
        infinite.LoadActiveKw = Curve((double.PositiveInfinity, -100));
        Assert.NotEmpty(ScenarioValidator.NormalizeAndValidate(infinite));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(0.05)]
    [InlineData(3601)]
    [InlineData(double.NaN)]
    public void InvalidSpeed_IsRejected(double speed)
    {
        var scenario = Valid();
        scenario.Speed = speed;

        Assert.Contains(ScenarioValidator.NormalizeAndValidate(scenario), e => e.Contains("倍速"));
        Assert.False(ScenarioValidator.IsValidSpeed(speed));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(3600)]
    public void ValidSpeed_IsAccepted(double speed)
    {
        var scenario = Valid();
        scenario.Speed = speed;

        Assert.Empty(ScenarioValidator.NormalizeAndValidate(scenario));
        Assert.True(ScenarioValidator.IsValidSpeed(speed));
    }
}
