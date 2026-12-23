namespace EssSimulator.EssDeviceSimModel.Station
{
    public enum GridFormingSourceFamily
    {
        Pcs,
        Diesel,
        Other
    }

    public enum GridFormingRole
    {
        Standby,
        Master,
        Follower,
        Blocked
    }

    /// <summary>构网源对外声明：同组（如同一黑启动同步组）允许共同成为 Master，不同组互斥。</summary>
    public sealed record GridFormingSourceClaim(
        string SourceId,
        GridFormingSourceFamily Family,
        string GroupId,
        int Priority,
        bool IsActivelyForming);

    public sealed record GridFormingRoleGrant(
        string SourceId,
        GridFormingSourceFamily Family,
        GridFormingRole Role,
        string? WinnerGroupId = null);

    /// <summary>
    /// 最小通用构网主源仲裁：仅已处于构网态的源参与竞争，按 Priority 数值小者优先，
    /// 同优先取 GroupId 字典序稳定结果；同组可多源并列，异组活跃器给出 Blocked。
    /// 仲裁只声明主从，不等同于潮流下垂/有功分配，也不会自行停止已并网的冲突源。
    /// </summary>
    public sealed class GridFormingArbiter
    {
        public IReadOnlyList<GridFormingRoleGrant> Arbitrate(IEnumerable<GridFormingSourceClaim> claims)
        {
            ArgumentNullException.ThrowIfNull(claims);
            var list = claims.ToList();
            if (list.Any(c => c == null))
                throw new ArgumentException("构网源声明不能包含 null", nameof(claims));
            if (list.Any(c => string.IsNullOrWhiteSpace(c.SourceId)))
                throw new ArgumentException("构网源必须有 SourceId", nameof(claims));
            if (list.Any(c => string.IsNullOrWhiteSpace(c.GroupId)))
                throw new ArgumentException("构网源必须有 GroupId", nameof(claims));
            if (list.Select(c => c.SourceId).Distinct(StringComparer.Ordinal).Count() != list.Count)
                throw new ArgumentException("构网源 SourceId 不能重复", nameof(claims));

            var activeGroups = list.Where(c => c.IsActivelyForming)
                .GroupBy(c => c.GroupId, StringComparer.Ordinal)
                .OrderBy(g => g.Min(c => c.Priority))
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .ToList();
            string? winner = activeGroups.Count > 0 ? activeGroups[0].Key : null;
            bool hasWinner = winner != null;
            return list.Select(c =>
            {
                if (c.IsActivelyForming && string.Equals(c.GroupId, winner, StringComparison.Ordinal))
                    return new GridFormingRoleGrant(c.SourceId, c.Family, GridFormingRole.Master, winner);
                if (c.IsActivelyForming)
                    return new GridFormingRoleGrant(c.SourceId, c.Family, GridFormingRole.Blocked, winner);
                return new GridFormingRoleGrant(
                    c.SourceId,
                    c.Family,
                    hasWinner ? GridFormingRole.Follower : GridFormingRole.Standby,
                    winner);
            }).ToList();
        }
    }
}
