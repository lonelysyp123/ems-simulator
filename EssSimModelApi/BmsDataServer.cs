using EssSimulator.EssDeviceSimModel;
using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using EssSimulator.EssDeviceSimModel.Bms;
using EssSimulator.EssDeviceSimModel.CellModels;
using EssSimulator.EssDeviceSimModel.Devices;
using EssSimulator.EssSimModelApi.Mappers;
using System.Linq;

namespace EssSimulator.EssSimModelApi
{
    /// <summary>
    /// BMS 协议镜像：构造时按单元注册 DTO，投影由 <see cref="ProtocolProjectionService"/> 在物理步进末尾调用。
    /// </summary>
    public class BmsDataService
    {
        private readonly int _unitCount;
        private readonly BatteryManagementSystemData[] _bmsDataList;
        private readonly IReadOnlyList<int> _clusterCounts;

        public BmsDataService(SimulatorConfig cfg, CellModelCatalog? cellModels = null)
        {
            var bmsCfgList = cfg.GetBmsDeviceConfigs();
            _unitCount = bmsCfgList.Count;
            _bmsDataList = new BatteryManagementSystemData[_unitCount];
            _clusterCounts = bmsCfgList.Select(x => x.ClusterCount).ToList();
            // 全局电芯模型：与 EnergyStorageSystem 使用同一选择，保证协议额定能量与物理模型一致。
            var cellModel = cellModels?.ResolveSelected();

            var store = SimulatorHost.Instance;
            for (int i = 0; i < _unitCount; i++)
            {
                var bmsCfg = bmsCfgList[i];
                _bmsDataList[i] = BmsDataGenerator.GenerateSampleData(
                    1, _clusterCounts[i], bmsCfg.PackCount, bmsCfg.CellSeriesCount, bmsCfg.CellInitialSoc, cellModel);
                var stack = _bmsDataList[i].BatteryStacks[0];

                // 空调默认开启、默认制冷设定 20°C（可经 Modbus 控制点 yt1/yt2 或 dpc 修改）
                if (_bmsDataList[i].AirConditioners.Count == 0)
                    _bmsDataList[i].AirConditioners.Add(new AirConditionerData { UnitId = 1 });
                _bmsDataList[i].AirConditioners[0].OnCommand = true;
                _bmsDataList[i].AirConditioners[0].CoolingSetpointCommand = 20f;
                float clusterEnergyKWh = (float)(
                    bmsCfg.PackCount
                    * bmsCfg.CellSeriesCount
                    * bmsCfg.CellParallelCount
                    * (cellModel?.NominalVoltage ?? bmsCfg.CellNominalVoltage)
                    * (cellModel?.NominalCapacityAh ?? bmsCfg.CellNominalCapacity)
                    / 1000.0);
                stack.NominalEnergyKWh = clusterEnergyKWh * bmsCfg.ClusterCount;
                stack.MaxCRate = 0.5f;
                stack.ManagedClusterCount = bmsCfg.ClusterCount;
                int seriesCells = Math.Max(1, bmsCfg.PackCount * bmsCfg.CellSeriesCount);
                stack.ManagedCellCount = Math.Max(1, bmsCfg.ClusterCount) * seriesCells * Math.Max(1, bmsCfg.CellParallelCount);
                foreach (var cluster in stack.Cluseter)
                {
                    cluster.Measurements.NominalEnergyKWh = clusterEnergyKWh;
                    cluster.Measurements.MaxCRate = 0.5f;
                    // 簇总压门限按本 BMS 的实际串联芯数初始化（260 串柜不能用 416 串默认值）
                    cluster.Thresholds = new ClusterThresholds(seriesCells);
                }
                store.Register($"bms{i + 1}", _bmsDataList[i]);
            }
        }

        public void Project(EnergyStorageSystem ess)
        {
            for (int i = 0; i < _unitCount && i < ess._bmsRackDevices.Count; i++)
            {
                BmsMapper.SyncTelemetryAndProtection(ess._bmsRackDevices[i], _bmsDataList[i]);
                ApplyAirConditionerControl(ess, i, _bmsDataList[i]);
                BmsThermalProbeMapper.Apply(ess.Thermal, i, _bmsDataList[i]);
            }

            if (_unitCount > 0)
                _bmsDataList[0].Timestamp = DateTime.Now;
        }

        // 保留供外部（Cmd.cs 等）直接调用的告警状态机（向后兼容）
        public void UpdateStateForUnder(ref bool? l1, ref bool? l2, ref bool? l3,
            float t1, float t2, float t3, float r1, float r2, float r3, double val)
            => BmsRackProtection.UpdateUnder(ref l1, ref l2, ref l3, t1, t2, t3, r1, r2, r3, val);

        public void UpdateStateForOver(ref bool? l1, ref bool? l2, ref bool? l3,
            float t1, float t2, float t3, float r1, float r2, float r3, double val)
            => BmsRackProtection.UpdateOver(ref l1, ref l2, ref l3, t1, t2, t3, r1, r2, r3, val);

        private static void ApplyAirConditionerControl(
            EnergyStorageSystem ess,
            int bmsIndex,
            BatteryManagementSystemData bmsData)
        {
            if (bmsData.AirConditioners.Count == 0)
                return;

            var ac = bmsData.AirConditioners[0];
            if (ac.OnCommand.HasValue)
                ess.Thermal.SetCabinetAirConditioningOn(bmsIndex, ac.OnCommand.Value);
            if (ac.CoolingSetpointCommand.HasValue && ac.CoolingSetpointCommand.Value > 0)
                ess.Thermal.SetCabinetCoolingSetpointC(bmsIndex, ac.CoolingSetpointCommand.Value);
        }
    }
}
