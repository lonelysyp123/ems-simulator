using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel.Battery
{
    /// <summary>从 appsettings BMS 配置构建四层电池堆模型。</summary>
    public static class BmsRackFactory
    {
        public static BatteryRackSimulator CreateRack(BmsDeviceConfig bmsCfg) =>
            CreateRack(bmsCfg, null);

        /// <summary>按全局选中的电芯模型构建电池堆；<paramref name="cellModel"/> 为空时沿用 BMS 配置里的兜底电芯参数。</summary>
        public static BatteryRackSimulator CreateRack(BmsDeviceConfig bmsCfg, CellModelConfig? cellModel) =>
            new(CreateRackConfiguration(bmsCfg, cellModel));

        public static RackConfiguration CreateRackConfiguration(BmsDeviceConfig bmsCfg) =>
            CreateRackConfiguration(bmsCfg, null);

        public static RackConfiguration CreateRackConfiguration(BmsDeviceConfig bmsCfg, CellModelConfig? cellModel) =>
            new()
            {
                ClusterCount = bmsCfg.ClusterCount,
                ClusterConfig = new ClusterConfiguration
                {
                    PackCount = bmsCfg.PackCount,
                    PackConfig = new PackConfiguration
                    {
                        SeriesCount = bmsCfg.CellSeriesCount,
                        ParallelCount = bmsCfg.CellParallelCount,
                        // 选中电芯模型时，电芯标称电压/容量以模型为准；BMS 配置中的值仅作兜底。
                        NominalVoltage = cellModel?.NominalVoltage ?? bmsCfg.CellNominalVoltage,
                        NominalCapacity = cellModel?.NominalCapacityAh ?? bmsCfg.CellNominalCapacity,
                        InitialSoc = bmsCfg.CellInitialSoc,
                        InitialSocRandomRange = 0,
                        PackInternalResistance = bmsCfg.PackInternalResistance,
                        CellModel = cellModel
                    },
                    ClusterInternalResistance = bmsCfg.ClusterInternalResistance
                },
                RackInternalResistance = bmsCfg.RackInternalResistance,
                PassiveBalance = MapPassiveBalance(bmsCfg.PassiveBalance)
            };

        private static RackPassiveBalanceConfig MapPassiveBalance(BmsPassiveBalanceConfig? src)
        {
            src ??= new BmsPassiveBalanceConfig();
            return new RackPassiveBalanceConfig
            {
                Enabled = src.Enabled,
                StartSocDelta = src.StartSocDelta,
                StopSocDelta = src.StopSocDelta,
                BalanceCRate = src.BalanceCRate,
                IdleOnly = src.IdleOnly,
                IdleCurrentThresholdA = src.IdleCurrentThresholdA,
                BleedAboveMinMargin = src.BleedAboveMinMargin
            };
        }
    }
}
