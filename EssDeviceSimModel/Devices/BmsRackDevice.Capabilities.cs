using EssSimulator.EssDeviceSimModel.Capabilities;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    public sealed partial class BmsRackDevice
    {
        public BmsPowerLimitEnvelope GetPowerLimitEnvelope()
        {
            var applied = _appliedLimitSnapshot;
            var state = _rack.GetRackState();
            bool blockedNow = state?.IsPcsLinked != true || state.IsFault != 0;
            if (applied != null && applied.FaultBlocked == blockedNow)
                return applied.Envelope;
            return BmsPowerLimitEnvelopeEvaluator.EvaluateSnapshot(_rack, _limitConfig).Envelope;
        }

        public DeviceCapabilityProfile GetCapabilityProfile()
        {
            var restrictions = new List<string>();
            if (HasBlockingFault)
                restrictions.Add($"fault:{FaultCode}");
            if (!IsLinked)
                restrictions.Add("pcs-unlinked");

            return new DeviceCapabilityProfile
            {
                DeviceId = DeviceId,
                ModelId = "bms",
                Family = DeviceModelFamily.Bms,
                Capabilities = DeviceCapability.StateOfChargeLimits | DeviceCapability.LocalProtection,
                ControlModes = new[] { "allow-charge-discharge" },
                Limits = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [DeviceLimitKeys.Soc] = Soc,
                    [DeviceLimitKeys.MaxChargePowerKw] = GetPowerLimitEnvelope().MaxChargePowerKw,
                    [DeviceLimitKeys.MaxDischargePowerKw] = GetPowerLimitEnvelope().MaxDischargePowerKw
                },
                Restrictions = restrictions
            };
        }
    }
}
