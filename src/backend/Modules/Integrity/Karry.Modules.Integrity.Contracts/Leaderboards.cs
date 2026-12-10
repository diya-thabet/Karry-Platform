namespace Karry.Modules.Integrity.Contracts;

/// <summary>
/// One line of a ranking: a site or a person, what they did in the period and how much of it stands out. What stands out
/// is the board's own: serious flags of a site, reversed tickets of a weighmaster, late decisions of a controller.
/// </summary>
public sealed record LeaderRow(string Key, string? Name, int Total, int Flagged);

/// <summary>A ranking, the most standing out first.</summary>
public sealed record Leaderboard(string Board, IReadOnlyList<LeaderRow> Rows)
{
    public const int Top = 20;

    public const string Sites = "sites";
    public const string Weighmasters = "weighmasters";
    public const string Controllers = "controllers";

    public static Leaderboard Of(string board, IEnumerable<LeaderRow> rows) =>
        new(board, [.. rows.OrderByDescending(r => r.Flagged).ThenByDescending(r => r.Total).ThenBy(r => r.Key, StringComparer.Ordinal).Take(Top)]);
}

/// <summary>A ranking a module can make from its own records (US-P3-INT-01 AC2).</summary>
public interface ILeaderboards
{
    Task<Leaderboard> RankAsync(DashboardScope scope, CancellationToken cancellationToken);
}
