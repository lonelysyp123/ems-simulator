namespace EssSimulator.EssDeviceSimModel.Station
{
    /// <summary>源侧或母线侧的有功/无功需求。正值为从源取用的感性负荷；发电注入用负值表示。</summary>
    public readonly record struct StationPowerDemand(double ActivePowerKw, double ReactivePowerKvar)
    {
        public static StationPowerDemand Zero => new(0, 0);
        public double ApparentPowerKva => Math.Sqrt(
            ActivePowerKw * ActivePowerKw + ReactivePowerKvar * ReactivePowerKvar);
        public bool IsFinite => double.IsFinite(ActivePowerKw) && double.IsFinite(ReactivePowerKvar);

        public StationPowerDemand Add(double activePowerKw, double reactivePowerKvar) =>
            new(ActivePowerKw + activePowerKw, ReactivePowerKvar + reactivePowerKvar);
    }

    /// <summary>
    /// 设备/母线可承接的容量边界。Reserve 表示即便当前未占用也须保留的备用容量；
    /// 实际可用于新增负荷的是总额度减去 Reserve。
    /// </summary>
    public readonly record struct StationPowerCapacity(
        double ActivePowerLimitKw,
        double ApparentPowerLimitKva,
        double ReserveActivePowerKw = 0,
        double ReserveApparentPowerKva = 0)
    {
        public double UsableActivePowerKw => Math.Max(0, ActivePowerLimitKw - ReserveActivePowerKw);
        public double UsableApparentPowerKva => Math.Max(0, ApparentPowerLimitKva - ReserveApparentPowerKva);

        public StationPowerFit Evaluate(StationPowerDemand demand)
        {
            if (!demand.IsFinite)
                return new StationPowerFit(false, 0, 0, "demand-non-finite");
            double usableP = UsableActivePowerKw;
            double usableS = UsableApparentPowerKva;
            double activeHeadroom = usableP - demand.ActivePowerKw;
            double apparentHeadroom = usableS - demand.ApparentPowerKva;
            bool fits = activeHeadroom >= -1e-6 && apparentHeadroom >= -1e-6;
            string reason = fits ? "ok"
                : activeHeadroom < -1e-6 ? "active-limit"
                : "apparent-limit";
            return new StationPowerFit(fits, activeHeadroom, apparentHeadroom, reason);
        }
    }

    public readonly record struct StationPowerFit(
        bool Fits,
        double ActiveHeadroomKw,
        double ApparentHeadroomKva,
        string Reason);
}
