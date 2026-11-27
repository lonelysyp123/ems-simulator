using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Thermal;

namespace EssSimulator.Tests.Thermal;

/// <summary>
/// 长步长（墙钟跳变）防护：
/// 进程挂起、系统睡眠或系统时钟校正会让两拍之间差出数十分钟，
/// 旧实现按 P·dt 一次性抽热，能把柜内空气一步拉到 -200 ℃ 量级。
/// </summary>
public class ThermalLongStepGuardTests
{
    private static BmsCabinetThermalConfig Cabinet() => new()
    {
        AirThermalCapacityJPerK = 80_000,
        ShellThermalCapacityJPerK = 200_000,
        BatteryThermalCapacityJPerK = 800_000,
        OutdoorToShellResistanceKPerW = 0.04,
        ShellToAirResistanceKPerW = 0.015,
        BatteryToAirResistanceKPerW = 0.005,
        HvacCoolingPowerW = 15_000,
        HvacSetpointCelsius = 20,
        HvacEnabled = true,
        HvacHysteresisCelsius = 2,
        HvacProportionalGainWPerK = 2500
    };

    [Fact]
    public void SixHourStep_WithHvacOn_DoesNotCoolCabinBelowSetpoint()
    {
        var zone = new BmsCabinetThermalZone("bms1", Cabinet(), initialTempCelsius: 29.8);
        double before = zone.CabinetAirCelsius;

        zone.Step(TimeSpan.FromHours(6), outdoorCelsius: 29.8);

        // 旧实现：29.8 - 15000·21600/80000 ≈ -4020 ℃
        Assert.True(zone.CabinetAirCelsius > 15,
            $"长步长把柜内空气拉到 {zone.CabinetAirCelsius:F1} ℃，应停在设定点附近");
        Assert.InRange(zone.CabinetAirCelsius, 19.0, 23.0);
        Assert.InRange(zone.BatteryNodeCelsius, before - 12, before + 12);
    }

    [Fact]
    public void SixHourStep_IdleBattery_StaysWithinPhysicalRange()
    {
        var zone = new BmsCabinetThermalZone("bms1", Cabinet(), initialTempCelsius: 32.0);

        zone.Step(TimeSpan.FromHours(6), outdoorCelsius: 30.0);

        Assert.InRange(zone.CabinetAirCelsius, -40, 125);
        Assert.InRange(zone.BatteryNodeCelsius, -40, 125);
        Assert.InRange(zone.ShellCelsius, -40, 125);
        Assert.True(zone.CabinetAirCelsius > 10, "柜内空气不应被空调拉到环境温度以下的老远");
    }

    [Fact]
    public void LongStep_IsEquivalentToFineStepping()
    {
        var coarse = new BmsCabinetThermalZone("coarse", Cabinet(), initialTempCelsius: 30);
        var fine = new BmsCabinetThermalZone("fine", Cabinet(), initialTempCelsius: 30);

        coarse.PendingBatteryHeatW = 5000;
        coarse.Step(TimeSpan.FromSeconds(60), outdoorCelsius: 30);

        for (int i = 0; i < 600; i++)
        {
            fine.PendingBatteryHeatW = 5000;
            fine.Step(TimeSpan.FromSeconds(0.1), outdoorCelsius: 30);
        }

        Assert.InRange(coarse.CabinetAirCelsius - fine.CabinetAirCelsius, -0.5, 0.5);
        Assert.InRange(coarse.BatteryNodeCelsius - fine.BatteryNodeCelsius, -1.0, 1.0);
    }

    [Fact]
    public void NormalStep_HvacClosedLoopStillCoolsToSetpoint()
    {
        var zone = new BmsCabinetThermalZone("bms1", Cabinet(), initialTempCelsius: 29.8);

        for (int i = 0; i < 36_000; i++) // 1 h @ 0.1 s
        {
            zone.PendingBatteryHeatW = 5000;
            zone.Step(TimeSpan.FromSeconds(0.1), outdoorCelsius: 29.8);
        }

        Assert.InRange(zone.CabinetAirCelsius, 20.0, 23.0);
        Assert.InRange(zone.BatteryNodeCelsius, 36.0, 44.0);
    }

    [Fact]
    public void AbsurdStepLength_IsBoundedAndFast()
    {
        var zone = new BmsCabinetThermalZone("bms1", Cabinet(), initialTempCelsius: 25);

        // 时钟跳变到一年后：不得拆出天量子步，也不得把温度拉到物理量程外
        var sw = System.Diagnostics.Stopwatch.StartNew();
        zone.Step(TimeSpan.FromDays(365), outdoorCelsius: 30);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"异常步长耗时 {sw.Elapsed.TotalSeconds:F1}s");
        Assert.InRange(zone.CabinetAirCelsius, -40, 125);
        Assert.InRange(zone.BatteryNodeCelsius, -40, 125);
    }

    [Fact]
    public void ZeroLengthStep_DoesNotThrowOrDrift()
    {
        var zone = new BmsCabinetThermalZone("bms1", Cabinet(), initialTempCelsius: 25);
        double t0 = zone.CabinetAirCelsius;

        zone.Step(TimeSpan.Zero, outdoorCelsius: 25);

        Assert.InRange(zone.CabinetAirCelsius, t0 - 1e-6, t0 + 1e-6);
    }
}

public class SimulationClockGuardTests
{
    [Fact]
    public void WallClockJump_IsClampedToConfiguredLimit()
    {
        var max = TimeSpan.FromSeconds(5);

        Assert.Equal(max, EnergyStorageSystem.ClampCycleElapsed(TimeSpan.FromHours(6), max));
        Assert.Equal(max, EnergyStorageSystem.ClampCycleElapsed(TimeSpan.FromMinutes(2), max));
    }

    [Fact]
    public void NormalInterval_IsUnchanged()
    {
        var max = TimeSpan.FromSeconds(5);
        var normal = TimeSpan.FromMilliseconds(200);

        Assert.Equal(normal, EnergyStorageSystem.ClampCycleElapsed(normal, max));
    }

    [Fact]
    public void NonPositiveLimit_DisablesClamp()
    {
        var huge = TimeSpan.FromHours(6);

        Assert.Equal(huge, EnergyStorageSystem.ClampCycleElapsed(huge, TimeSpan.Zero));
        Assert.Equal(huge, EnergyStorageSystem.ClampCycleElapsed(huge, TimeSpan.FromSeconds(-1)));
    }
}
