using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Propagation
{
    /// <summary>
    /// 孤岛模式下柴发作为 35 kV 母线的唯一 V/f 源。构网状态由设备内部的
    /// 单源仲裁、建压斜坡和出口断路器逻辑决定，其他构网源存在时不注入。
    /// </summary>
    internal sealed class DieselGeneratorBusVoltageSource : IBusVoltageSource
    {
        private readonly DieselGeneratorDevice _generator;
        private readonly bool _dedicatedStsSourceZone;

        public DieselGeneratorBusVoltageSource(DieselGeneratorDevice generator, bool dedicatedStsSourceZone = false)
        {
            _generator = generator;
            _dedicatedStsSourceZone = dedicatedStsSourceZone;
        }

        public string SourceId => $"{_generator.DeviceId}:island-vf";

        public bool IsInjecting(DeviceStepContext context) =>
            (!context.MainBreakerClosed || _dedicatedStsSourceZone)
            && _generator.TryGetIslandVoltageInjection(out _, out _);

        public (double LineVoltageV, double FrequencyHz) GetInjection(DeviceStepContext context) =>
            (!context.MainBreakerClosed || _dedicatedStsSourceZone)
            && _generator.TryGetIslandVoltageInjection(out var v, out var f)
                ? (v, f)
                : (0, 0);
    }
}
