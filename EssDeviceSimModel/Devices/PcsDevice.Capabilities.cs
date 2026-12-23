using EssSimulator.EssDeviceSimModel.Capabilities;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    public sealed partial class PcsDevice
    {
        public DeviceCapabilityProfile GetCapabilityProfile()
        {
            var restrictions = new List<string>();
            if (_currentState.FaultType != 0)
                restrictions.Add($"fault:{_currentState.FaultType}");
            if (_currentState.Mode == OperationMode.Off)
                restrictions.Add("stopped");
            if (!_gridState.IsAvailable && _currentState.GMode == GridMode.GridConnected)
                restrictions.Add("grid-unavailable");
            if (IsBlackStartActive)
                restrictions.Add("blackstart-active");

            return new DeviceCapabilityProfile
            {
                DeviceId = DeviceId,
                ModelId = "pcs",
                Family = DeviceModelFamily.Pcs,
                Capabilities = DeviceCapability.InjectActivePower
                    | DeviceCapability.AbsorbActivePower
                    | DeviceCapability.InjectReactivePower
                    | DeviceCapability.AbsorbReactivePower
                    | DeviceCapability.GridFollowing
                    | DeviceCapability.GridForming
                    | DeviceCapability.BlackStart
                    | DeviceCapability.Synchronization
                    | DeviceCapability.LocalProtection
                    | DeviceCapability.FaultInjection,
                ControlModes = new[] { "pq-grid-connected", "vf-island", "black-start", "standby", "stop" },
                Limits = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [DeviceLimitKeys.RatedActivePowerKw] = _config.RatedPower,
                    [DeviceLimitKeys.MaxActivePowerKw] = _config.MaxPower,
                    [DeviceLimitKeys.MaxChargePowerKw] = GetEffectiveActivePowerLimits().MaxChargePowerKw,
                    [DeviceLimitKeys.MaxDischargePowerKw] = GetEffectiveActivePowerLimits().MaxDischargePowerKw,
                    [DeviceLimitKeys.AcNominalLineVoltageV] = _config.AcVoltageNominal,
                    [DeviceLimitKeys.NominalFrequencyHz] = _config.FrequencyNominal,
                    [DeviceLimitKeys.MaxAcCurrentA] = _config.MaxCurrent,
                    [DeviceLimitKeys.DcVoltageMinV] = _config.DcVoltageRangeMin,
                    [DeviceLimitKeys.DcVoltageMaxV] = _config.DcVoltageRangeMax
                },
                Restrictions = restrictions
            };
        }
    }
}
