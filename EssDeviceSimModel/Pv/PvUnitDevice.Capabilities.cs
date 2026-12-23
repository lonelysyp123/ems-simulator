using EssSimulator.EssDeviceSimModel.Capabilities;

namespace EssSimulator.EssDeviceSimModel.Pv
{
    public sealed partial class PvUnitDevice
    {
        public DeviceCapabilityProfile GetCapabilityProfile()
        {
            var restrictions = new List<string>();
            if (!_gridAvailable)
                restrictions.Add("grid-unavailable");
            if (!_inverters.Any(i => i.IsExternalRunCommand))
                restrictions.Add("stopped");
            if (_inverters.Any(i => i.GetCurrentState().FaultType != 0))
                restrictions.Add("inverter-fault");

            return new DeviceCapabilityProfile
            {
                DeviceId = DeviceId,
                ModelId = "pv",
                Family = DeviceModelFamily.Pv,
                Capabilities = DeviceCapability.InjectActivePower
                    | DeviceCapability.InjectReactivePower
                    | DeviceCapability.GridFollowing
                    | DeviceCapability.Curtailment,
                ControlModes = new[] { "mppt", "curtailment", "stop" },
                Limits = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [DeviceLimitKeys.RatedActivePowerKw] = RatedPowerKw,
                    [DeviceLimitKeys.RatedReactivePowerKvar] = RatedReactivePowerKvar,
                    [DeviceLimitKeys.AcNominalLineVoltageV] = _config.UnitXfSecondaryV,
                    ["inverterCount"] = InverterCount
                },
                Restrictions = restrictions
            };
        }
    }
}
