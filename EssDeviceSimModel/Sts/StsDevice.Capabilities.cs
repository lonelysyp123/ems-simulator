using EssSimulator.EssDeviceSimModel.Capabilities;

namespace EssSimulator.EssDeviceSimModel.Sts
{
    public sealed partial class StsDevice
    {
        public DeviceCapabilityProfile GetCapabilityProfile()
        {
            var snapshot = GetSnapshot();
            var restrictions = new List<string>();
            if (!snapshot.AutoTransferEnabled)
                restrictions.Add("auto-transfer-disabled");
            if (!snapshot.AutoRetransferEnabled)
                restrictions.Add("auto-retransfer-disabled");
            if (snapshot.RunState == StsRunState.LockedOut)
                restrictions.Add("locked-out");
            if (snapshot.Alarms != StsAlarm.None)
                restrictions.Add($"alarm:{snapshot.Alarms}");

            var capabilities = DeviceCapability.SourceSelection
                | DeviceCapability.Switching
                | DeviceCapability.LocalProtection;
            if (snapshot.AutoTransferEnabled)
                capabilities |= DeviceCapability.AutomaticTransfer;
            if (snapshot.AutoRetransferEnabled)
                capabilities |= DeviceCapability.AutomaticRetransfer;

            return new DeviceCapabilityProfile
            {
                DeviceId = DeviceId,
                ModelId = "sts",
                Family = DeviceModelFamily.Sts,
                Capabilities = capabilities,
                ControlModes = new[] { "manual-transfer", "auto-transfer", "auto-retransfer", "hold-open", "reset" },
                Limits = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [DeviceLimitKeys.RatedCurrentA] = _config.RatedCurrentA,
                    [DeviceLimitKeys.RatedConductionLossKw] = _config.RatedConductionLossKw,
                    [DeviceLimitKeys.AcNominalLineVoltageV] = _profile.NominalLineVoltageV,
                    [DeviceLimitKeys.NominalFrequencyHz] = _profile.NominalFrequencyHz,
                    [DeviceLimitKeys.PoleCount] = _config.ResolvePoleCount(_profile)
                },
                Restrictions = restrictions
            };
        }
    }
}
