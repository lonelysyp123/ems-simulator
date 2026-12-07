using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Bms;
using EssSimulator.EssSimModelApi.BatteryManagementSystem;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;

namespace EssSimulator.EssSimModelApi
{
    public static class BmsDataGenerator
    {
        private static readonly Random random = new Random();

        public static BatteryManagementSystemData GenerateSampleData(int stackCount = 1, int clustersPerStack = 5) =>
            GenerateSampleData(stackCount, clustersPerStack, packCount: 4, cellsPerPack: 104, initialSoc: 0.5);

        /// <summary>
        /// 按实际 BMS 拓扑与电芯模型生成初始镜像：
        /// 单体数 = PackCount × CellsPerPack，初始电压取所选电芯模型在该 SOC 下的 OCV，
        /// 避免 260 串柜沿用 416 串样本或固定 3.6 V 理想值。
        /// </summary>
        public static BatteryManagementSystemData GenerateSampleData(
            int stackCount,
            int clustersPerStack,
            int packCount,
            int cellsPerPack,
            double initialSoc,
            CellModelConfig? cellModel = null)
        {
            int cellsPerCluster = Math.Max(1, packCount) * Math.Max(1, cellsPerPack);
            double soc = Math.Clamp(initialSoc, 0.0, 1.0);
            var ocvProfile = cellModel != null ? new CellOcvProfile(cellModel) : CellOcvProfile.Default;
            float cellOcv = (float)ocvProfile.GetVoltageFromSOC(soc, 0, false);

            var bmsData = new BatteryManagementSystemData
            {
                Timestamp = DateTime.Now
            };

            // 生成电池堆数据
            for (int i = 0; i < stackCount; i++)
            {
                var stack = new BatteryStack
                {
                    StackId = i + 1,
                    GridConnectStatus = 2,
                    GridConnectCommand = 0,
                    BlackStartCommand = 0,
                    BlackStartEnterSuccess = 0,
                    BlackStartStatus = 0,
                    IsPcsLinked = true,
                    TotalVoltage = cellOcv * cellsPerCluster,
                    Current = 0,
                    Power = 0,
                    SOC = (float)soc,
                    SOH = 100,
                    OperationStatus = 0
                };

                // 生成电池簇数据
                for (int j = 0; j < clustersPerStack; j++)
                    stack.Cluseter.Add(GenerateClusterData(j + 1, cellsPerCluster, cellOcv));

                bmsData.BatteryStacks.Add(stack);
            }

            return bmsData;
        }

        private static BatteryCluster GenerateClusterData(int clusterId, int cellCount, float cellOcv)
        {
            var cluster = new BatteryCluster
            {
                ClusterId = clusterId,
                Measurements = new ClusterBasicMeasurements()
                {
                    Insulation = 1500,
                    InsulationMinus = 750,
                    InsulationPlus = 750,
                    HVB1Temp = 25,
                    HVB2Temp = 25,
                },
                Alarms = new ClusterAlarms()
                // Mild/Moderate/Severe 保持默认 false；由真实保护评估或外部写入置位，避免启动随机假告警。
            };

            // 单体电压按 OCV 曲线初始化，数量与真实拓扑一致
            for (int i = 0; i < cellCount; i++)
                cluster.ClusterCellVoltages.CellVoltages[i] = cellOcv;

            // 温度样本同样按单体数生成，避免 260 串柜残留 416 串样本
            for (int i = 0; i < cellCount; i++)
                cluster.ClusterCellTemperatures.CellTemperatures[i] = 25f;

            for (int i = 0; i < 16; i++)
                cluster.ClusterCellTemperatures.PositivePoleTemperatures[i] = 25f;

            return cluster;
        }

        private static AirConditionerData GenerateAirConditionerData(int unitId)
        {
            return new AirConditionerData
            {
                UnitId = unitId,
                CabinetTemp = 25 + random.Next(-3, 3),
                CabinetHumidity = 50 + random.Next(-10, 10),
                CompressorStatus = random.NextDouble() > 0.3
            };
        }

       
        private static void WriteBmsApiStackClassPropertiesToFile()
        {
            try
            {
                string filePath = "batStackProperties.txt";
                using (StreamWriter writer = new StreamWriter(filePath))
                {
                    //堆定义字段信息
                    foreach (PropertyInfo property in typeof(BatteryStack).GetProperties())
                    {
                        writer.WriteLine($"model=4|arg1=batStack.{property.Name}|arg2 = |arg3 = |arg4=1000");
                    }
                    //告警字段信息
                    foreach (PropertyInfo property in typeof(BatteryStack).GetProperties())
                    {
                        writer.WriteLine($"model=4|arg1=batStack.{property.Name}|arg2 = |arg3 = |arg4=1000");
                    }
                }
                Console.WriteLine($"成功写入文件: {Path.GetFullPath(filePath)}");
            }
            catch (UnauthorizedAccessException)
            {
                Console.WriteLine("错误: 没有文件写入权限");
            }
            catch (IOException ex)
            {
                Console.WriteLine($"文件写入错误: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误: {ex.Message}");
            }
        }

        private static void WriteBmsApiClusterClassPropertiesToFile()
        {
            try
            {
                string filePath = "batClusterProperties.txt";
                using (StreamWriter writer = new StreamWriter(filePath,true))
                {
                    for(int clusterid = 0; clusterid < 10; clusterid++)
                    {
                        //簇基础测量信息
                        foreach (PropertyInfo property in typeof(ClusterBasicMeasurements).GetProperties())
                        {
                            writer.WriteLine($"model=4|arg1=batCluseter[{clusterid}].Measurements.{property.Name}|arg2 = |arg3 = |arg4=1000");
                        }
                    }
                    for (int clusterid = 0; clusterid < 10; clusterid++)
                    {
                        //单体电压
                        for (int i = 0; i < 416; i++)
                        {
                            writer.WriteLine($"model=4|arg1=batCluseter[{clusterid}].ClusterCellVoltages.CellVoltages[{i}]|arg2 = |arg3 = |arg4=1000");
                        }
                        //单体温度
                        for (int i = 0; i < 208; i++)
                        {
                            writer.WriteLine($"model=4|arg1=batCluseter[{clusterid}].ClusterCellTemperatures.CellTemperatures[{i}]|arg2 = |arg3 = |arg4=1000");
                        }
                        //极柱温度
                        for (int i = 0; i < 16; i++)
                        {
                            writer.WriteLine($"model=4|arg1=batCluseter[{clusterid}].ClusterCellTemperatures.PoleTemperatures[{i}]|arg2 = |arg3 = |arg4=1000");
                        }
                    }

                    for(int clusterid = 0; clusterid < 10; clusterid++)
                    {
                        //簇告警信息
                        foreach (PropertyInfo property in typeof(ClusterAlarms).GetProperties())
                        {
                            writer.WriteLine($"model=4|arg1=batCluseter[{clusterid}].Alarms.{property.Name}|arg2 = |arg3 = |arg4=1000");
                        }
                    }


                }
                Console.WriteLine($"成功写入文件: {Path.GetFullPath(filePath)}");
            }
            catch (UnauthorizedAccessException)
            {
                Console.WriteLine("错误: 没有文件写入权限");
            }
            catch (IOException ex)
            {
                Console.WriteLine($"文件写入错误: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误: {ex.Message}");
            }
        }
        // 其他Generate方法类似...
    }
}
