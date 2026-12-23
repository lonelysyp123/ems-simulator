using System;

namespace EssSimulator.EssDeviceSimModel
{
    public enum RampCurve
    {
        Linear,
        Quadratic,
        SquareRoot
    }

    public enum OperationMode
    {
        Off,
        Standby,
        Normal,
    }

    public enum GridMode
    {
        GridConnected,
        Islanded
    }

    public enum BlackStartPhase
    {
        Inactive = 0,
        /// <summary>DC 就绪、自检，AC 未输出。</summary>
        Preparing = 1,
        /// <summary>V/f 软启动：电压/频率按斜坡爬升。</summary>
        SoftStarting = 2,
        /// <summary>闭环调压：追踪设定，可因限流导致母线电压滞后。</summary>
        VoltageRegulating = 3,
        /// <summary>母线已达标，稳态构网。</summary>
        Synchronized = 4,
        /// <summary>活母线上跟网（PQ），不注入 V/f 电压源。</summary>
        Following = 5
    }

    public class PcsConfiguration
    {
        public double RatedPower { get; set; }
        public double MaxPower { get; set; }
        public double Efficiency { get; set; }
        public double DcVoltageRangeMin { get; set; }
        public double DcVoltageRangeMax { get; set; }
        public double AcVoltageRangeMin { get; set; }
        public double AcVoltageRangeMax { get; set; }
        public double AcVoltageNominal { get; set; }
        public double FrequencyNominal { get; set; }
        public double MaxCurrent { get; set; }

        // 暂态建模参数
        public double TransientSubStepMs { get; set; } = 10;
        public double VoltageControllerTauMs { get; set; } = 15;
        public double InrushPeakMultiplier { get; set; } = 6.0;
        public double InrushDecayTauMs { get; set; } = 300;
        public double InrushTriggerVoltageFrac { get; set; } = 0.15;
        public double DvDtTripThresholdVPerSec { get; set; } = 500;
        public double DvDtRideThroughMs { get; set; } = 100;
    }

    public class PcsState
    {
        public OperationMode Mode { get; set; }
        public GridMode GMode { get; set; }
        public double DcVoltage { get; set; }
        public double DcCurrent { get; set; }
        public double AcVoltage { get; set; }
        public double AcCurrent { get; set; }
        public double ActivePower { get; set; }
        public double ReactivePower { get; set; }
        public double Frequency { get; set; }
        public double Temperature { get; set; }
        public double ActivePowerSettingVal { get; set; }
        public double ReactivePowerSettingVal { get; set; }
        public double PowerFatorSettingVal { get; set; }
        public double DcCCSettingVal { get; set; }
        public double DcCVSettingVal { get; set; }
        public double DcCPSettingVal { get; set; }
        public double DcProtectChgCurrent { get; set; }
        public double DcProtectChgVoltage { get; set; }
        public double DcProtectDsgCurrent { get; set; }
        public double DcProtectDsgVoltage { get; set; }
        public double DcLimitChgCurrent { get; set; }
        public double DcLimitChgVoltage { get; set; }
        public double DcLimitDsgCurrent { get; set; }
        public double DcLimitDsgVoltage { get; set; }
        public double DcLimitChgPower { get; set; }
        public double DcLimitDsgPower { get; set; }
        public ushort FaultType { get; set; }
        public string? FaultMessage { get; set; }
        /// <summary>电网过压异常（交流侧电压高于 AcVoltageRangeMax）。</summary>
        public bool GridOverVoltage { get; set; }
        /// <summary>电网欠压异常（交流侧电压低于 AcVoltageRangeMin）。</summary>
        public bool GridUnderVoltage { get; set; }
        public double DailyChargeEnergy { get; set; }
        public double TotalChargeEnergy { get; set; }
        public double DailyDischargeEnergy { get; set; }
        public double TotalDischargeEnergy { get; set; }
        /// <summary>直流侧累计充电电量 kWh（按 DcVoltage × DcCurrent 积分）。</summary>
        public double DcTotalChargeEnergy { get; set; }
        /// <summary>直流侧累计放电电量 kWh。</summary>
        public double DcTotalDischargeEnergy { get; set; }
        public DateTime Timestamp { get; set; }
        public double IslandVoltageCommandV { get; set; }
        public double IslandVoltageEffectiveV { get; set; }
        /// <summary>当前生效的充电/放电有功上限（PCS 与 BMS 包络的交集；NaN=尚未由设备发布）。</summary>
        public double ChargePowerLimitKw { get; set; } = double.NaN;
        public double DischargePowerLimitKw { get; set; } = double.NaN;
        public bool BlackStartEnabled { get; set; }
        public BlackStartPhase BlackStartPhase { get; set; }
        public double FormingPhaseRad { get; set; }

        // 暂态保护状态（模型内部，暂不映射到 EMU 协议）
        public double DvDt { get; set; }              // 电压变化率(V/s)
        public double InrushCurrentA { get; set; }     // 当前涌流电流(A)
        public double InrushPeakA { get; set; }       // 本轮涌流峰值(A)
        public ushort ProtectionFlags { get; set; }    // 保护标志位
        // bit0=dV/dt越限, bit1=dV/dt跳闸, bit2=涌流激活, bit3=涌流过流
    }

    public class GridState
    {
        public double Voltage { get; set; }
        public double Frequency { get; set; }
        public bool IsAvailable { get; set; }
    }
}
