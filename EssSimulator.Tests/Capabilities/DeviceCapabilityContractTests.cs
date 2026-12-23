using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Battery;
using EssSimulator.EssDeviceSimModel.Capabilities;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Pv;
using EssSimulator.EssDeviceSimModel.Sts;
using PcsConfig = EssSimulator.EssDeviceSimModel.Model.PcsDeviceConfig;

namespace EssSimulator.Tests.Capabilities;

public class DeviceCapabilityContractTests
{
    [Fact]
    public void ModelCards_CoverFirstFiveFamilies_WithUniqueIdsAndExistingEvidence()
    {
        var cards = DeviceModelCardRegistry.All;
        Assert.Equal(new[] { "pcs", "bms", "pv", "diesel-generator", "sts" },
            cards.Select(c => c.ModelId).ToArray());
        Assert.Equal(cards.Count, cards.Select(c => c.ModelId).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var card in cards)
        {
            Assert.False(string.IsNullOrWhiteSpace(card.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(card.Purpose));
            Assert.NotEmpty(card.Capabilities);
            Assert.NotEmpty(card.Parameters);
            Assert.NotEmpty(card.Assumptions);
            Assert.NotEmpty(card.ExcludedBehaviors);
            Assert.NotEmpty(card.ValidationTests);
            Assert.All(card.Capabilities, c =>
            {
                Assert.False(string.IsNullOrWhiteSpace(c.Id));
                Assert.False(string.IsNullOrWhiteSpace(c.Evidence));
            });
            // 卡片引用的验证类必须真实存在，避免能力声明与测试证据脱节。
            var testTypes = typeof(DeviceCapabilityContractTests).Assembly.GetTypes()
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var reference in card.ValidationTests)
            {
                string typeName = reference.Split('.').Last();
                Assert.True(testTypes.Contains(typeName), $"{card.ModelId} 引用了不存在的测试类 {reference}");
            }
        }
    }

    [Fact]
    public void Devices_ExposeProfilesReferencingTheirModelCard()
    {
        var pcs = PcsDeviceFactory.Create("pcs_test", new PcsConfig
        {
            AcNominalLineVoltageV = 690,
            FrequencyHz = 50,
            DcVoltageRangeMinV = 1000,
            DcVoltageRangeMaxV = 1500,
            MaxCurrentA = 1000,
            RatedPowerKw = 1725,
            MaxPowerKw = 1897.5
        });
        var bms = new BmsRackDevice("bms_test", BmsRackFactory.CreateRack(new BmsDeviceConfig { ClusterCount = 1 }));
        var pv = new PvUnitDevice("pv_test", new PvUnitConfig());
        var diesel = new DieselGeneratorDevice("dg_test", new DieselGeneratorConfig
        {
            EnableIslandMode = true
        });
        var sts = new StsDevice("sts_test", new StsDeviceConfig
        {
            AutoTransferEnabled = true,
            AutoRetransferEnabled = true
        });

        IDeviceCapabilityProvider[] devices = { pcs, bms, pv, diesel, sts };
        foreach (var device in devices)
        {
            var profile = device.GetCapabilityProfile();
            Assert.NotEqual(DeviceCapability.None, profile.Capabilities);
            Assert.NotEmpty(profile.ControlModes);
            Assert.NotEmpty(profile.Limits);
            Assert.NotNull(DeviceModelCardRegistry.Find(profile.ModelId));
            Assert.Equal(profile.Family, DeviceModelCardRegistry.GetRequired(profile.ModelId).Family);
            Assert.False(string.IsNullOrWhiteSpace(profile.DeviceId));
        }

        Assert.True(pcs.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.GridForming));
        Assert.True(pcs.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.BlackStart));
        Assert.True(bms.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.StateOfChargeLimits));
        Assert.True(pv.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.Curtailment));
        Assert.True(diesel.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.GridForming));
        Assert.True(sts.GetCapabilityProfile().Capabilities.HasFlag(DeviceCapability.AutomaticRetransfer));
    }

    [Fact]
    public void Profiles_AreConditionalOnConfiguredCapabilitiesAndCurrentRestrictions()
    {
        var dieselNoIsland = new DieselGeneratorDevice("dg_no_island", new DieselGeneratorConfig());
        var noIsland = dieselNoIsland.GetCapabilityProfile();
        Assert.False(noIsland.Capabilities.HasFlag(DeviceCapability.GridForming));
        Assert.Contains("islanding-disabled", noIsland.Restrictions);
        Assert.Contains("engine-stopped", noIsland.Restrictions);

        var stsOff = new StsDevice("sts_auto_off", new StsDeviceConfig
        {
            AutoTransferEnabled = false,
            AutoRetransferEnabled = false
        });
        var off = stsOff.GetCapabilityProfile();
        Assert.False(off.Capabilities.HasFlag(DeviceCapability.AutomaticTransfer));
        Assert.False(off.Capabilities.HasFlag(DeviceCapability.AutomaticRetransfer));
        Assert.Contains("auto-transfer-disabled", off.Restrictions);
        Assert.Contains("auto-retransfer-disabled", off.Restrictions);
        Assert.True(off.Capabilities.HasFlag(DeviceCapability.SourceSelection));

        var rack = BmsRackFactory.CreateRack(new BmsDeviceConfig { ClusterCount = 1 });
        var bms = new BmsRackDevice("bms_unlinked", rack);
        Assert.Contains("pcs-unlinked", bms.GetCapabilityProfile().Restrictions);
        bms.SetPcsLinked(true);
        Assert.DoesNotContain("pcs-unlinked", bms.GetCapabilityProfile().Restrictions);
    }
}
