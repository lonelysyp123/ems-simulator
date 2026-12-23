using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Capabilities;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    public sealed partial class DieselGeneratorDevice
    {
        public DeviceCapabilityProfile GetCapabilityProfile()
        {
            var snapshot = GetSnapshot();
            var restrictions = new List<string>();
            if (snapshot.Alarms != DieselGeneratorAlarm.None)
                restrictions.Add($"alarm:{snapshot.Alarms}");
            if (!snapshot.EnableIslandMode)
                restrictions.Add("islanding-disabled");
            if (snapshot.EmergencyStopActive)
                restrictions.Add("emergency-stop");
            if (!snapshot.EngineRunning)
                restrictions.Add("engine-stopped");

            var capabilities = DeviceCapability.InjectActivePower
                | DeviceCapability.InjectReactivePower
                | DeviceCapability.GridFollowing
                | DeviceCapability.Synchronization
                | DeviceCapability.LocalProtection
                | DeviceCapability.FaultInjection;
            var controlModes = new List<string> { "pq-grid-connected", "start", "stop", "sync-and-connect" };
            if (snapshot.EnableIslandMode)
            {
                capabilities |= DeviceCapability.GridForming | DeviceCapability.IntentionalIslanding;
                controlModes.Add("vf-island");
            }

            return new DeviceCapabilityProfile
            {
                DeviceId = DeviceId,
                ModelId = "diesel-generator",
                Family = DeviceModelFamily.DieselGenerator,
                Capabilities = capabilities,
                ControlModes = controlModes,
                Limits = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [DeviceLimitKeys.RatedActivePowerKw] = _config.RatedPowerKw,
                    [DeviceLimitKeys.MaxActivePowerKw] = _maxActivePowerKw,
                    [DeviceLimitKeys.MinActivePowerKw] = _minActivePowerKw,
                    [DeviceLimitKeys.RatedApparentPowerKva] = _ratedApparentPowerKva,
                    [DeviceLimitKeys.AcNominalLineVoltageV] = _config.AcNominalLineVoltageV,
                    [DeviceLimitKeys.NominalFrequencyHz] = _config.FrequencyNominalHz
                },
                Restrictions = restrictions
            };
        }
    }
}
