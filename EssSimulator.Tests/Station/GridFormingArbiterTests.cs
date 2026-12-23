using EssSimulator.EssDeviceSimModel.Station;

namespace EssSimulator.Tests.Station;

public class GridFormingArbiterTests
{
    private static GridFormingSourceClaim Claim(
        string id, string group, int priority, bool active,
        GridFormingSourceFamily family = GridFormingSourceFamily.Pcs) =>
        new(id, family, group, priority, active);

    [Fact]
    public void SameActiveGroup_AllowsParallelMasters_AndOtherActiveGroupsAreBlocked()
    {
        var arbiter = new GridFormingArbiter();
        var result = arbiter.Arbitrate(new[]
        {
            Claim("pcs1", "pcsstation", 1, active: true),
            Claim("pcs2", "pcsstation", 1, active: true),
            Claim("dg", "diesel", 10, active: true, GridFormingSourceFamily.Diesel),
            Claim("pcs3", "pcsstation", 1, active: false)
        });

        Assert.Equal(GridFormingRole.Master, result.Single(r => r.SourceId == "pcs1").Role);
        Assert.Equal(GridFormingRole.Master, result.Single(r => r.SourceId == "pcs2").Role);
        var dg = result.Single(r => r.SourceId == "dg");
        Assert.Equal(GridFormingRole.Blocked, dg.Role);
        Assert.Equal("pcsstation", dg.WinnerGroupId);
        Assert.Equal(GridFormingRole.Follower, result.Single(r => r.SourceId == "pcs3").Role);
    }

    [Fact]
    public void NoActiveSource_AllStandby_AndSingleDieselCanBeMaster()
    {
        var arbiter = new GridFormingArbiter();
        var idle = arbiter.Arbitrate(new[]
        {
            Claim("pcs1", "pcsstation", 1, active: false),
            Claim("dg", "diesel", 10, active: false, GridFormingSourceFamily.Diesel)
        });
        Assert.All(idle, r => Assert.Equal(GridFormingRole.Standby, r.Role));

        var diesel = arbiter.Arbitrate(new[]
        {
            Claim("pcs1", "pcsstation", 1, active: false),
            Claim("dg", "diesel", 10, active: true, GridFormingSourceFamily.Diesel)
        });
        Assert.Equal(GridFormingRole.Master, diesel.Single(r => r.SourceId == "dg").Role);
        Assert.Equal(GridFormingRole.Follower, diesel.Single(r => r.SourceId == "pcs1").Role);
    }

    [Fact]
    public void EqualPriority_UsesStableGroupIdAndRejectsDuplicateSourceIds()
    {
        var arbiter = new GridFormingArbiter();
        var result = arbiter.Arbitrate(new[]
        {
            Claim("a", "zeta", 5, active: true),
            Claim("b", "alpha", 5, active: true)
        });
        Assert.Equal(GridFormingRole.Master, result.Single(r => r.SourceId == "b").Role);
        Assert.Equal(GridFormingRole.Blocked, result.Single(r => r.SourceId == "a").Role);
        Assert.Throws<ArgumentException>(() => arbiter.Arbitrate(new[]
        {
            Claim("dup", "a", 1, true), Claim("dup", "b", 2, false)
        }));
    }
}
