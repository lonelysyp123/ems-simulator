using System;
using System.Collections.Generic;
using System.Linq;

namespace EssSimulator.EssSimModelApi.BatteryManagementSystem
{
public class ClusterBasicMeasurements
    {
        [System.Runtime.Serialization.IgnoreDataMember]
        public float NominalEnergyKWh { get; set; } = 5016f / 12f;

        [System.Runtime.Serialization.IgnoreDataMember]
        public float MaxCRate { get; set; } = 0.5f;

        public float? TotalVoltage { get; set; } // 簇端总电压
        /// <summary>簇平衡总电压：仅由 SOC 决定，用于把允许功率换算成允许电流，避免端电压随电流变化的代数反馈。</summary>
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? TotalOpenCircuitVoltage { get; set; }
        public float? Current { get; set; } // 簇端电流
        public float? Power { get; set; } // 簇端功率
        public float? SOC { get; set; } // 荷电状态
        public float? SOH { get; set; } // 健康状态
        public float? Insulation { get; set; } // 绝缘值
        public float? InsulationPlus { get; set; } // 正极对地绝缘值
        public float? InsulationMinus { get; set; } // 负极对地绝缘值
        public int? OperationStatus { get; set; } // 运行状态码
        // 电压相关
        public float? MaxCellVoltage { get; set; } // 最大单体电压
        /// <summary>最大单体平衡开路电压：用于充电限值的电压降额，不含充电电流引起的瞬时极化与内阻压升。</summary>
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? MaxCellOpenCircuitVoltage { get; set; }
        public int? MaxCellVoltageId { get; set; } // 最大单体编号
        public float? MinCellVoltage { get; set; } // 最小单体电压
        /// <summary>最小单体平衡开路电压：用于放电限值的电压降额。</summary>
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? MinCellOpenCircuitVoltage { get; set; }
        public int? MinCellVoltageId { get; set; } // 最小单体编号
        public float? AvgCellVoltage { get; set; } // 单体平均电压
        public float? CellVoltageSum { get; set; } // 单体累加和总压

        // 温度相关
        public float? MaxCellTemp { get; set; } // 最大单体温度
        public int? MaxCellTempId { get; set; } // 最大温度单体编号
        public float? MinCellTemp { get; set; } // 最小单体温度
        public int? MinCellTempId { get; set; } // 最小温度单体编号
        public float? AvgCellTemp { get; set; } // 单体平均温度
        public float? HVB1Temp { get; set; } // 高压箱温度1
        public float? HVB2Temp { get; set; } // 高压箱温度2

        // SOC相关
        public float? MaxCellSOC { get; set; } // 最大单体SOC
        public float? MinCellSOC { get; set; } // 最小单体SOC

        /// <summary>BMS 每步限值快照缓存的功率/电流（与 PCS 可执行包络同源）；为空时回退旧 getter 计算。</summary>
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? CachedMaxChargePowerKw { get; set; }
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? CachedMaxDischargePowerKw { get; set; }
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? CachedMaxChargeCurrentA { get; set; }
        [System.Runtime.Serialization.IgnoreDataMember]
        public float? CachedMaxDischargeCurrentA { get; set; }

        public float? MaxChargePower // 最大允许充电功率
        { 
            get
            {
                if (CachedMaxChargePowerKw.HasValue)
                    return CachedMaxChargePowerKw.Value;
                if (!SOC.HasValue) return null;
                float basePower = Math.Max(0f, NominalEnergyKWh) * Math.Max(0f, MaxCRate);
                float? limitVoltage = MaxCellOpenCircuitVoltage is > 0 ? MaxCellOpenCircuitVoltage : MaxCellVoltage;
                float factor = BmsCurrentLimitDerating.ChargeLimitFactor(
                    SOC.Value, MinCellTemp, MaxCellTemp, limitVoltage);
                return basePower * factor;
            }
        } 

        public float? MaxDischargePower // 最大允许放电功率
        { 
            get
            {
                if (CachedMaxDischargePowerKw.HasValue)
                    return CachedMaxDischargePowerKw.Value;
                if (!SOC.HasValue) return null;
                float basePower = Math.Max(0f, NominalEnergyKWh) * Math.Max(0f, MaxCRate);
                float? limitVoltage = MinCellOpenCircuitVoltage is > 0 ? MinCellOpenCircuitVoltage : MinCellVoltage;
                float factor = BmsCurrentLimitDerating.DischargeLimitFactor(
                    SOC.Value, MinCellTemp, MaxCellTemp, limitVoltage);
                return basePower * factor;
            }
        } 

        public float? MaxChargeCurrent // 最大充电电流
        { 
            get
            {
                if (CachedMaxChargeCurrentA.HasValue)
                    return CachedMaxChargeCurrentA.Value;
                // 用平衡总电压换算，避免充电电流抬高端电压后反向压低“最大充电电流”的代数振荡。
                float? voltage = TotalOpenCircuitVoltage is > 0 ? TotalOpenCircuitVoltage : TotalVoltage;
                if (MaxChargePower.HasValue && voltage.HasValue && voltage.Value > 0)
                {
                    return MaxChargePower.Value * 1000 / voltage.Value;
                }
                else
                {
                    return null;
                }
            }
        } 

        public float? MaxDischargeCurrent // 最大放电电流
        { 
            get
            {
                if (CachedMaxDischargeCurrentA.HasValue)
                    return CachedMaxDischargeCurrentA.Value;
                float? voltage = TotalOpenCircuitVoltage is > 0 ? TotalOpenCircuitVoltage : TotalVoltage;
                if (MaxDischargePower.HasValue && voltage.HasValue && voltage.Value > 0)
                {
                    return MaxDischargePower.Value * 1000 / voltage.Value;
                }
                else
                {
                    return null;
                }
            }
        } 

    }
}
