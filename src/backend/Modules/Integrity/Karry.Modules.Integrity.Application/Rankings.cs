using Karry.Modules.Integrity.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Application;

/// <summary>The rankings each module makes, together (US-P3-INT-01 AC2). Company-wide: the endpoint's permission says who.</summary>
public sealed class RankingOperations(IEnumerable<ILeaderboards> boards, TimeProvider clock)
{
    public async Task<Result<IReadOnlyList<Leaderboard>>> RankAsync(int? days, CancellationToken cancellationToken)
    {
        var looked = days ?? DashboardOperations.ShortTrend;
        if (looked is not (DashboardOperations.ShortTrend or DashboardOperations.LongTrend))
        {
            return DashboardOperations.DaysInvalid;
        }

        var scope = DashboardPeriod.Of(clock, looked);
        var ranked = new List<Leaderboard>();
        foreach (var board in boards)
        {
            ranked.Add(await board.RankAsync(scope, cancellationToken).ConfigureAwait(false));
        }

        return Result.Success<IReadOnlyList<Leaderboard>>([.. ranked.OrderBy(b => b.Board, StringComparer.Ordinal)]);
    }
}
