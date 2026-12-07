using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Interface;
using EssSimulator.EssDeviceSimModel.Model;

namespace EssSimulator.EssDeviceSimModel.Devices
{
    public sealed class MeterSimulator : IMeterDevice
    {
        private double _forwardKwh;
        private double _reverseKwh;
        private double _forwardKvarh;
        private double _reverseKvarh;

        public MeterSimulator(string deviceId, MeterInstanceConfig config)
        {
            DeviceId = deviceId;
            Config = config;
            Port = CreatePort(config.Pt.Connection);
            Telemetry = new MeterTelemetry();
        }

        public string DeviceId { get; }
        public ElectricalDeviceKind Kind => ElectricalDeviceKind.Meter;
        public MeterInstanceConfig Config { get; }
        public MeterTelemetry Telemetry { get; private set; }
        public ElectricalPort Port { get; }
        public IReadOnlyList<ElectricalPort> Ports => new[] { Port };

        public void SampleFrom(AcInternalQuantities primaryQuantities, TimeSpan step)
        {
            // 方向只作用于电表读数：反向等价于 CT 极性接反，不能改变母线实际潮流。
            var measured = ApplyDirection(primaryQuantities, Config.Direction);

            double hours = step.TotalHours;
            if (measured.ActivePowerKw >= 0)
                _forwardKwh += measured.ActivePowerKw * hours;
            else
                _reverseKwh -= measured.ActivePowerKw * hours;

            if (measured.ReactivePowerKvar >= 0)
                _forwardKvarh += measured.ReactivePowerKvar * hours;
            else
                _reverseKvarh -= measured.ReactivePowerKvar * hours;

            Telemetry = MeterQuantityConverter.CreateTelemetry(
                measured,
                Config.Pt,
                Config.Ct,
                Config.ReportedQuantity);

            Telemetry = new MeterTelemetry
            {
                Primary = Telemetry.Primary,
                Secondary = Telemetry.Secondary,
                ReportedTerminal = Telemetry.ReportedTerminal,
                ForwardActiveEnergyKwh = _forwardKwh,
                ReverseActiveEnergyKwh = _reverseKwh,
                ForwardReactiveEnergyKvarh = _forwardKvarh,
                ReverseReactiveEnergyKvarh = _reverseKvarh
            };

            AcPortHelper.WriteAcOutput(Port, measured);
        }

        private static AcInternalQuantities ApplyDirection(
            AcInternalQuantities quantities,
            MeterDirection direction)
        {
            if (direction != MeterDirection.Reverse)
                return quantities;

            return new AcInternalQuantities
            {
                Connection = quantities.Connection,
                LineVoltageV = quantities.LineVoltageV,
                // 电流取反后 P=√3·U·I·cosφ 与 Q=√3·U·I·sinφ 同步取反，
                // 幅值/视在功率仍为正，功率因数随 P 变号。
                LineCurrentA = direction.Apply(quantities.LineCurrentA),
                PhaseAngleDeg = quantities.PhaseAngleDeg,
                FrequencyHz = quantities.FrequencyHz
            };
        }

        public void Step(DeviceStepContext context, TimeSpan step)
        {
            // 测量设备不改变网络；SampleFrom 由求解器在 S8 阶段调用。
        }

        private static ElectricalPort CreatePort(ThreePhaseConnection connection)
        {
            var empty = new AcInternalQuantities { Connection = connection };
            return new ElectricalPort
            {
                PortId = "measurement",
                Kind = PortKind.MeasurementTap,
                Input = ElectricalPortSnapshot.FromAc(empty),
                Output = ElectricalPortSnapshot.FromAc(empty)
            };
        }
    }
}
