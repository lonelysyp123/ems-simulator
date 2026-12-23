using EssSimulator.EssDeviceSimModel.Station;
using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Station;

public class StationPowerBudgetTests
{
    [Fact]
    public void Capacity_ChecksActiveAndApparentIncludingReserve()
    {
        var capacity = new StationPowerCapacity(
            ActivePowerLimitKw: 1000,
            ApparentPowerLimitKva: 1250,
            ReserveActivePowerKw: 50,
            ReserveApparentPowerKva: 100);

        Assert.True(capacity.Evaluate(new StationPowerDemand(950, 0)).Fits);
        var pOver = capacity.Evaluate(new StationPowerDemand(951, 0));
        Assert.False(pOver.Fits);
        Assert.Equal("active-limit", pOver.Reason);

        // S 扣除备用后为 1150 kVA；即使有功未超，Q 使 S 越界也要拒绝。
        Assert.True(capacity.Evaluate(new StationPowerDemand(800, 800)).Fits);
        var sOver = capacity.Evaluate(new StationPowerDemand(800, 850));
        Assert.False(sOver.Fits);
        Assert.Equal("apparent-limit", sOver.Reason);
        Assert.True(sOver.ApparentHeadroomKva < 0);
        Assert.True(sOver.ActiveHeadroomKw > 0);
    }

    [Fact]
    public void Capacity_RejectsInvalidDemandWithoutRewritingNumbers()
    {
        var capacity = new StationPowerCapacity(1000, 1250);
        var fit = capacity.Evaluate(new StationPowerDemand(double.NaN, 0));
        Assert.False(fit.Fits);
        Assert.Equal("demand-non-finite", fit.Reason);
        Assert.Equal(0, fit.ActiveHeadroomKw);
        Assert.Equal(0, fit.ApparentHeadroomKva);
    }

    [Fact]
    public void StsInputPrediction_IncludesConductionLossBeforeStationAdmission()
    {
        var device = new StsDevice("sts_pred", new StsDeviceConfig
        {
            VoltageProfileId = StsVoltageProfileCatalog.Mv35kId,
            RatedCurrentA = 20,
            RatedConductionLossKw = 50
        });
        var predicted = device.PredictInputDemand(600, 100, 35000);

        Assert.True(predicted.ActivePowerKw > 600);
        Assert.Equal(100, predicted.ReactivePowerKvar);
        double expectedCurrent = Math.Sqrt(600 * 600 + 100 * 100) * 1000 / (35000 * Math.Sqrt(3));
        double expectedLoss = 50 * Math.Pow(expectedCurrent / 20, 2);
        Assert.Equal(600 + expectedLoss, predicted.ActivePowerKw, 3);
    }
}
