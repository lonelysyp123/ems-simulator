using EssSimulator.EssDeviceSimModel;

namespace EssSimulator.EssDeviceSimModel.Pv
{
    /// <summary>Logger4000 站级汇总与子阵控制（Device ID 247）。</summary>
    public sealed class PvLogger
    {
        public const int ForwardedDeviceCount = 25;

        /// <summary>有功/无功百分比寄存器系数，分辨率 0.1%。</summary>
        private const double PercentRegisterScale = 10;

        private readonly PvUnitDevice _unit;
        private readonly object _commandGate = new();
        private DateTime _stamp;
        private double _activePercent = 100;
        private double _reactivePercent;
        private double _powerFactorSet = 1;
        private double _activeKwSet;
        private double _reactiveKvarSet;
        private ushort _onOff = 1;

        public PvLogger(PvUnitDevice unit)
        {
            _unit = unit ?? throw new ArgumentNullException(nameof(unit));
            ConnectedDeviceCount = ForwardedDeviceCount;
            UnlatchState = 1;
            _activeKwSet = unit.RatedPowerKw;
        }

        public int ConnectedDeviceCount { get; }
        public int FaultDeviceCount { get; private set; }
        public ushort RunState { get; private set; }
        public ushort UnlatchState { get; set; }
        public double TotalActivePowerW { get; private set; }
        public double TotalReactivePowerVar { get; private set; }
        public double ApparentPowerVa { get; private set; }
        public double DailyYieldKwh { get; private set; }
        public double TotalYieldKwh { get; private set; }
        public double MonthlyYieldKwh { get; private set; }
        public double AnnualYieldKwh { get; private set; }
        public double MinAdjustableActivePowerKw { get; private set; }
        public double MaxAdjustableActivePowerKw { get; private set; }
        public double MinAdjustableReactivePowerKvar { get; private set; }
        public double MaxAdjustableReactivePowerKvar { get; private set; }
        public double NominalActivePowerKw { get; private set; }
        public double NominalReactivePowerKvar { get; private set; }
        public int GridConnectedDeviceCount { get; private set; }
        public int OffGridDeviceCount { get; private set; }
        public double Pt100_1C { get; private set; }
        public double Pt100_2C { get; private set; }
        public double Adc1Voltage { get; set; }
        public double Adc1CurrentMa { get; set; }
        public double Adc2Voltage { get; set; }
        public double Adc2CurrentMa { get; set; }
        public double Adc3Voltage { get; set; }
        public double Adc3CurrentMa { get; set; }
        public double Adc4Voltage { get; set; }
        public double Adc4CurrentMa { get; set; }
        public uint DigitalInputBitmap { get; private set; }
        public bool OilTemperatureAlarm { get; private set; }
        public bool OilTemperatureTrip { get; private set; }
        public bool WindingTemperatureAlarm { get; private set; }
        public bool WindingTemperatureTrip { get; private set; }
        public ushort DoRmuTrip { get; set; }
        public ushort DoLvFan { get; set; }
        public ushort Do3 { get; set; }
        public ushort Do4 { get; set; }

        public ushort SubarrayOnOff
        {
            get { lock (_commandGate) return _onOff; }
            set
            {
                lock (_commandGate)
                {
                    _onOff = (ushort)(value != 0 ? 1 : 0);
                    _unit.SyncExternalRunCommand(_onOff != 0);
                }
            }
        }

        public double SubarrayActivePowerKw
        {
            get { lock (_commandGate) return _activeKwSet; }
            set
            {
                lock (_commandGate)
                {
                    _activeKwSet = Math.Clamp(value, 0, _unit.RatedPowerKw);
                    _activePercent = QuantizePercent(_unit.RatedPowerKw > 0 ? _activeKwSet / _unit.RatedPowerKw * 100 : 0);
                    _unit.SetActivePowerCommand(_activeKwSet);
                }
            }
        }

        public double SubarrayActivePowerPercent
        {
            get { lock (_commandGate) return _activePercent; }
            set
            {
                lock (_commandGate)
                {
                    double pct = QuantizePercent(Math.Clamp(value, 0, 100));
                    if (Math.Abs(pct - _activePercent) < 1e-9)
                        return;
                    SubarrayActivePowerKw = _unit.RatedPowerKw * pct / 100.0;
                }
            }
        }

        public double SubarrayReactivePowerKvar
        {
            get { lock (_commandGate) return _reactiveKvarSet; }
            set
            {
                lock (_commandGate)
                {
                    var qLimit = _unit.RatedReactivePowerKvar;
                    _reactiveKvarSet = Math.Clamp(value, -qLimit, qLimit);
                    _reactivePercent = QuantizePercent(qLimit > 0 ? _reactiveKvarSet / qLimit * 100 : 0);
                    _unit.SetReactivePowerCommand(_reactiveKvarSet);
                }
            }
        }

        public double SubarrayReactivePowerPercent
        {
            get { lock (_commandGate) return _reactivePercent; }
            set
            {
                lock (_commandGate)
                {
                    double pct = QuantizePercent(Math.Clamp(value, -100, 100));
                    if (Math.Abs(pct - _reactivePercent) < 1e-9)
                        return;
                    SubarrayReactivePowerKvar = _unit.RatedReactivePowerKvar * pct / 100.0;
                }
            }
        }

        public double SubarrayPowerFactor
        {
            get { lock (_commandGate) return _powerFactorSet; }
            set
            {
                lock (_commandGate)
                {
                    _powerFactorSet = Math.Clamp(value, -1, 1);
                    double mag = Math.Max(0.2, Math.Abs(_powerFactorSet));
                    double p = Math.Max(_activeKwSet, 1e-6);
                    double q = p * Math.Tan(Math.Acos(Math.Clamp(mag, 0, 1)));
                    if (_powerFactorSet < 0)
                        q = -q;
                    SubarrayReactivePowerKvar = q;
                }
            }
        }

        /// <summary>百分比按寄存器系数取整，使回读与设定一致，避免控制扫描把量化结果当成新命令。</summary>
        private static double QuantizePercent(double percent) =>
            Math.Round(percent * PercentRegisterScale, MidpointRounding.ToEven) / PercentRegisterScale;

        public void Refresh(DateTime timeStamp, TimeSpan step)
        {
            double pKw = 0, qKvar = 0, daily = 0, total = 0;
            int grid = 0;
            foreach (var inv in _unit.Inverters)
            {
                var st = inv.GetCurrentState();
                pKw += st.ActivePower;
                qKvar += st.ReactivePower;
                daily += st.DailyDischargeEnergy;
                total += st.TotalDischargeEnergy;
                if (st.Mode == OperationMode.Normal)
                    grid++;
            }

            if (_stamp != default && _stamp.Month != timeStamp.Month)
                MonthlyYieldKwh = 0;
            if (_stamp != default && _stamp.Year != timeStamp.Year)
                AnnualYieldKwh = 0;
            double dKwh = Math.Max(0, pKw) * Math.Max(0, step.TotalHours);
            MonthlyYieldKwh += dKwh;
            AnnualYieldKwh += dKwh;
            _stamp = timeStamp;

            TotalActivePowerW = pKw * 1000.0;
            TotalReactivePowerVar = qKvar * 1000.0;
            ApparentPowerVa = Math.Sqrt(TotalActivePowerW * TotalActivePowerW + TotalReactivePowerVar * TotalReactivePowerVar);
            DailyYieldKwh = daily;
            TotalYieldKwh = total;
            NominalActivePowerKw = _unit.RatedPowerKw;
            NominalReactivePowerKvar = _unit.RatedReactivePowerKvar;
            SumAdjustableLimits(out double maxP, out double maxQ);
            MinAdjustableActivePowerKw = 0;
            MaxAdjustableActivePowerKw = maxP;
            MinAdjustableReactivePowerKvar = -maxQ;
            MaxAdjustableReactivePowerKvar = maxQ;
            GridConnectedDeviceCount = grid;
            OffGridDeviceCount = 0;
            FaultDeviceCount = 0;
            RunState = (ushort)(grid > 0 ? 1 : 0);

            var xf = _unit.Transformer;
            Pt100_1C = xf.OilTemperatureC;
            Pt100_2C = xf.WindingTemperatureC;
            OilTemperatureAlarm = xf.OilAlarm;
            OilTemperatureTrip = xf.OilTrip;
            WindingTemperatureAlarm = xf.WindingAlarm;
            WindingTemperatureTrip = xf.WindingTrip;
            DigitalInputBitmap = BuildDin(xf);
        }

        /// <summary>
        /// 可调上限按仍能并网发电的逆变器汇总：有功取 min(额定, 交流可发)，无功取这些逆变器的额定无功。
        /// 停机、电网断开或交流可发接近 0 的逆变器不计入。
        /// </summary>
        private void SumAdjustableLimits(out double maxActiveKw, out double maxReactiveKvar)
        {
            maxActiveKw = 0;
            maxReactiveKvar = 0;
            foreach (var inv in _unit.Inverters)
            {
                if (!inv.IsExternalRunCommand || inv.GetCurrentState().Mode != OperationMode.Normal)
                    continue;
                if (inv.LimitReason is "电网断开" or "停机")
                    continue;
                double availableAc = Math.Max(0, inv.AvailableAcPowerKw);
                maxActiveKw += Math.Min(inv.RatedPowerKw, availableAc);
                if (availableAc > 0.5)
                    maxReactiveKvar += inv.RatedReactivePowerKvar;
            }
        }

        private static uint BuildDin(PvTransformerMonitor xf)
        {
            uint bits = 0;
            bits |= 1u << 0;  // 门关
            bits |= 1u << 1;  // 烟感正常
            bits |= 1u << 2;  // QFA 合
            bits |= 1u << 3;  // SPD1 正常
            if (xf.OilAlarm) bits |= 1u << 7;
            if (xf.OilTrip) bits |= 1u << 8;
            if (xf.WindingAlarm) bits |= 1u << 11;
            if (xf.WindingTrip) bits |= 1u << 12;
            bits |= 1u << 13; // 环网柜烟感正常
            bits |= 1u << 14; // 环网柜门关
            bits |= 1u << 15; // 所用变室门关
            return bits;
        }
    }
}
