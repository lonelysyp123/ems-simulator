using EssSimulator.Web.Scenarios;

namespace EssSimulator.Tests.Web;

/// <summary>场景曲线求值：线性插值、首末钳位、空曲线不驱动。</summary>
public class ScenarioCurveEvaluatorTests
{
    private static ScenarioCurve Curve(params (double T, double V)[] points)
    {
        var curve = new ScenarioCurve();
        foreach (var (t, v) in points)
            curve.Points.Add(new ScenarioCurvePoint { TimeSeconds = t, Value = v });
        return curve;
    }

    [Fact]
    public void Evaluate_EmptyCurve_ReturnsNull()
    {
        Assert.Null(ScenarioCurveEvaluator.Evaluate(null, 10));
        Assert.Null(ScenarioCurveEvaluator.Evaluate(new List<ScenarioCurvePoint>(), 10));
    }

    [Fact]
    public void Evaluate_InterpolatesLinearlyBetweenPoints()
    {
        var curve = Curve((0, -100), (60, -400));

        Assert.Equal(-100, ScenarioCurveEvaluator.Evaluate(curve.Points, 0));
        Assert.Equal(-250, ScenarioCurveEvaluator.Evaluate(curve.Points, 30)!.Value, 6);
        Assert.Equal(-400, ScenarioCurveEvaluator.Evaluate(curve.Points, 60));
    }

    [Fact]
    public void Evaluate_ClampsBeforeFirstAndAfterLastPoint()
    {
        var curve = Curve((10, 200), (20, 800));

        Assert.Equal(200, ScenarioCurveEvaluator.Evaluate(curve.Points, 0));
        Assert.Equal(200, ScenarioCurveEvaluator.Evaluate(curve.Points, 10));
        Assert.Equal(800, ScenarioCurveEvaluator.Evaluate(curve.Points, 20));
        Assert.Equal(800, ScenarioCurveEvaluator.Evaluate(curve.Points, 9999));
    }

    [Fact]
    public void Evaluate_SinglePoint_IsConstant()
    {
        var curve = Curve((5, 25));

        Assert.Equal(25, ScenarioCurveEvaluator.Evaluate(curve.Points, 0));
        Assert.Equal(25, ScenarioCurveEvaluator.Evaluate(curve.Points, 500));
    }

    [Fact]
    public void Evaluate_ManyPoints_FindsCorrectSegment()
    {
        var curve = Curve((0, 0), (10, 100), (20, 50), (30, 75), (40, 25));

        Assert.Equal(75, ScenarioCurveEvaluator.Evaluate(curve.Points, 15)!.Value, 6);    // 区间 (10,100)-(20,50)
        Assert.Equal(62.5, ScenarioCurveEvaluator.Evaluate(curve.Points, 25)!.Value, 6);  // 区间 (20,50)-(30,75)
        Assert.Equal(50, ScenarioCurveEvaluator.Evaluate(curve.Points, 35)!.Value, 6);    // 区间 (30,75)-(40,25)
    }

    [Fact]
    public void DurationSeconds_TakesMaxAcrossCurves()
    {
        var scenario = new ScenarioDefinition
        {
            LoadActiveKw = Curve((0, -100), (60, -200)),
            LoadReactiveKvar = Curve((0, 0), (30, 10)),
            IrradianceWm2 = Curve((0, 0), (120, 1000)),
            TemperatureC = Curve()
        };

        Assert.Equal(120, ScenarioCurveEvaluator.DurationSeconds(scenario));
        Assert.Equal(0, ScenarioCurveEvaluator.DurationSeconds(new ScenarioDefinition()));
    }
}
