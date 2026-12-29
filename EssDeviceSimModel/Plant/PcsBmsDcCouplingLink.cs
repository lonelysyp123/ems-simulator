using System;
using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssDeviceSimModel.Interface;
using EssSimulator.EssDeviceSimModel.Thermal;

namespace EssSimulator.EssDeviceSimModel.Plant
{
    /// <summary>
    /// PCS↔BMS 直流耦合边：环境温、V/I 交换、损耗登记，以及电池节点温度同步。
    /// 功率降额不做温度反馈：是否降功率只由 PCS / 对应 BMS 的告警与故障信息决定。
    /// </summary>
    public sealed class PcsBmsDcCouplingLink
    {
        public PcsBmsDcCouplingLink(PcsDevice pcs, BmsRackDevice bms, int thermalCabinetIndex)
        {
            Pcs = pcs ?? throw new ArgumentNullException(nameof(pcs));
            Bms = bms ?? throw new ArgumentNullException(nameof(bms));
            ThermalCabinetIndex = thermalCabinetIndex;
        }

        public PcsDevice Pcs { get; }
        public BmsRackDevice Bms { get; }
        public int ThermalCabinetIndex { get; }

        public void Step(
            PlantThermalSystem thermal,
            DateTime simTime,
            TimeSpan elapsed,
            TimeSpan integrationElapsed)
        {
            ArgumentNullException.ThrowIfNull(thermal);

            double cabinetAir = thermal.GetBmsAmbientCelsius(ThermalCabinetIndex);
            double pcsAmbient = thermal.Enabled ? cabinetAir : thermal.OutdoorCelsius;

            // 电池节点温度同步到 BMS 设备：作为电芯热环境（节点温度越高，电芯散热效率越低）。
            Bms.ApplyBatteryNodeTemperature(
                ThermalCabinetIndex >= 0 && ThermalCabinetIndex < thermal.Cabinets.Count
                    ? thermal.Cabinets[ThermalCabinetIndex].BatteryNodeCelsius
                    : cabinetAir);

            ((ITemperatureAware)Pcs).ApplyAmbientTemperature(pcsAmbient);
            ((ITemperatureAware)Bms).ApplyAmbientTemperature(cabinetAir);

            // 每步生成一次 BMS 限值快照：PCS 本步应用，DTO 投影读取同一份 AppliedLimitSnapshot。
            var snapshot = Bms.RefreshLimitSnapshot(elapsed);
            ApplySnapshotLimits(Pcs, snapshot);

            if (Bms.IsLinked)
            {
                var rackState = Bms.Rack.GetRackState();
                if (rackState == null)
                    return;

                Pcs.Update(rackState.TotalVoltage, rackState.IsFault, simTime, elapsed, integrationElapsed);
                double rackCurrent = -Pcs.GetCurrentState().DcCurrent;
                Bms.UpdatePhysics(rackCurrent, cabinetAir, simTime, integrationElapsed);
            }
            else
            {
                Pcs.Update(0, 0, simTime, elapsed, integrationElapsed);
                Bms.UpdatePhysics(0, cabinetAir, simTime, integrationElapsed);
            }

            thermal.RecordCabinetHeatWatts(
                ThermalCabinetIndex,
                ((IElectricalLossSource)Bms).GetElectricalLossWatts());
        }

        private static void ApplySnapshotLimits(PcsDevice pcs, BmsLimitSnapshot snapshot)
        {
            double chargeLimitKw = snapshot.Envelope.MaxChargePowerKw;
            double dischargeLimitKw = snapshot.Envelope.MaxDischargePowerKw;
            if (snapshot.PowerBasis == BmsPowerBasis.Dc)
            {
                // BMS 功率点为电池直流侧；PCS 有功设定为交流侧。充电交流取电大于直流接收，放电交流送出小于直流释放。
                double eff = pcs.PowerConversionEfficiency;
                chargeLimitKw /= eff;
                dischargeLimitKw *= eff;
            }
            pcs.ApplyBmsPowerLimits(
                chargeLimitKw,
                dischargeLimitKw,
                faultBlocked: snapshot.FaultBlocked);
        }
    }
}
