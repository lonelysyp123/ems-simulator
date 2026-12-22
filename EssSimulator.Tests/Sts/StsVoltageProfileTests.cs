using EssSimulator.EssDeviceSimModel.Sts;

namespace EssSimulator.Tests.Sts;

public class StsVoltageProfileTests
{
    [Fact]
    public void Catalog_ContainsTheFourRequestedLevels_WithIndependentParameters()
    {
        var profiles = StsVoltageProfileCatalog.All;
        Assert.Equal(new double[] { 380, 690, 10000, 35000 },
            profiles.Select(p => p.NominalLineVoltageV).ToArray());
        Assert.Equal(4, profiles.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.QualifyConfirmSec).Distinct().Count());
        Assert.Equal(4, profiles.Select(p => p.DropoutConfirmSec).Distinct().Count());
        Assert.Equal(4, profiles.Select(p => p.MinOpenIntervalSec).Distinct().Count());

        var lv380 = StsVoltageProfileCatalog.Get(StsVoltageProfileCatalog.Lv380Id);
        Assert.Equal(380, lv380.NominalLineVoltageV);
        Assert.Equal(4, lv380.DefaultPoleCount);
        Assert.True(lv380.SupportsNeutralSwitching);
        Assert.Equal(380 * lv380.QualifyVoltageMinPu, lv380.QualifyVoltageMinV, 6);

        var mv35 = StsVoltageProfileCatalog.Get(StsVoltageProfileCatalog.Mv35kId);
        Assert.Equal(35000, mv35.NominalLineVoltageV);
        Assert.Equal(3, mv35.DefaultPoleCount);
        Assert.False(mv35.SupportsNeutralSwitching);
    }

    [Fact]
    public void Catalog_IsCaseInsensitive_AndRejectsUnknownIds()
    {
        Assert.True(StsVoltageProfileCatalog.TryGet("LV-690", out var profile));
        Assert.Equal(690, profile.NominalLineVoltageV);
        Assert.False(StsVoltageProfileCatalog.TryGet("unknown", out _));
        Assert.Throws<ArgumentException>(() => StsVoltageProfileCatalog.Get("unknown"));
    }

    [Fact]
    public void EveryProfile_HasOrderedHysteresisAndFrequencyWindows()
    {
        foreach (var p in StsVoltageProfileCatalog.All)
        {
            Assert.True(p.NominalLineVoltageV > 0);
            Assert.True(p.NominalFrequencyHz > 0);
            Assert.True(0 < p.DropoutVoltageMinPu && p.DropoutVoltageMinPu < p.QualifyVoltageMinPu);
            Assert.True(p.QualifyVoltageMinPu < 1 && 1 < p.QualifyVoltageMaxPu);
            Assert.True(p.QualifyVoltageMaxPu < p.DropoutVoltageMaxPu);
            Assert.True(0 < p.DropoutFrequencyMinHz && p.DropoutFrequencyMinHz < p.QualifyFrequencyMinHz);
            Assert.True(p.QualifyFrequencyMinHz < p.NominalFrequencyHz && p.NominalFrequencyHz < p.QualifyFrequencyMaxHz);
            Assert.True(p.QualifyFrequencyMaxHz < p.DropoutFrequencyMaxHz);
            Assert.True(p.QualifyConfirmSec >= 0);
            Assert.True(p.DropoutConfirmSec >= 0);
            Assert.True(p.MinOpenIntervalSec >= 0);
            Assert.Contains(p.DefaultPoleCount, p.AllowedPoleCounts);
        }
    }
}
