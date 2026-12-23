namespace EssSimulator.EssDeviceSimModel.Capabilities
{
    /// <summary>设备在自己的适用边界内具备的能力；站级控制器只能依赖这些公开能力，不读取私有状态。</summary>
    [Flags]
    public enum DeviceCapability
    {
        None = 0,
        InjectActivePower = 1 << 0,
        AbsorbActivePower = 1 << 1,
        InjectReactivePower = 1 << 2,
        AbsorbReactivePower = 1 << 3,
        GridFollowing = 1 << 4,
        GridForming = 1 << 5,
        BlackStart = 1 << 6,
        IntentionalIslanding = 1 << 7,
        Synchronization = 1 << 8,
        AutomaticTransfer = 1 << 9,
        AutomaticRetransfer = 1 << 10,
        Curtailment = 1 << 11,
        StateOfChargeLimits = 1 << 12,
        LocalProtection = 1 << 13,
        FaultInjection = 1 << 14,
        SourceSelection = 1 << 15,
        Switching = 1 << 16,
        Metering = 1 << 17
    }

    public enum DeviceModelFamily
    {
        Pcs,
        Bms,
        Pv,
        DieselGenerator,
        Sts,
        Grid,
        Breaker,
        Transformer,
        Load,
        Meter,
        Svg
    }

    /// <summary>某台具体设备当前的公开能力描述。限制项使用统一键，便于站级控制器能力查询。</summary>
    public sealed class DeviceCapabilityProfile
    {
        public string DeviceId { get; init; } = string.Empty;
        public string ModelId { get; init; } = string.Empty;
        public DeviceModelFamily Family { get; init; }
        public DeviceCapability Capabilities { get; init; }
        public IReadOnlyList<string> ControlModes { get; init; } = Array.Empty<string>();
        public IReadOnlyDictionary<string, double> Limits { get; init; } =
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> Restrictions { get; init; } = Array.Empty<string>();
    }

    /// <summary>设备模型向站级控制/校验层暴露自身能力的唯一入口。</summary>
    public interface IDeviceCapabilityProvider
    {
        DeviceCapabilityProfile GetCapabilityProfile();
    }

    /// <summary>动态能力档案中 Limits 的稳定键，避免各模型/控制器自行拼写字符串。</summary>
    public static class DeviceLimitKeys
    {
        public const string RatedActivePowerKw = "ratedActivePowerKw";
        public const string MaxActivePowerKw = "maxActivePowerKw";
        public const string MinActivePowerKw = "minActivePowerKw";
        public const string RatedReactivePowerKvar = "ratedReactivePowerKvar";
        public const string MaxReactivePowerKvar = "maxReactivePowerKvar";
        public const string RatedApparentPowerKva = "ratedApparentPowerKva";
        public const string AcNominalLineVoltageV = "acNominalLineVoltageV";
        public const string NominalFrequencyHz = "nominalFrequencyHz";
        public const string MaxAcCurrentA = "maxAcCurrentA";
        public const string DcVoltageMinV = "dcVoltageMinV";
        public const string DcVoltageMaxV = "dcVoltageMaxV";
        public const string RatedCurrentA = "ratedCurrentA";
        public const string RatedConductionLossKw = "ratedConductionLossKw";
        public const string PoleCount = "poleCount";
        public const string Soc = "soc";
        public const string MaxChargePowerKw = "maxChargePowerKw";
        public const string MaxDischargePowerKw = "maxDischargePowerKw";
    }
}
