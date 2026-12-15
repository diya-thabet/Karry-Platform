using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A line of a purchase request: one part for one place on one machine. No price: Karry does not know it.</summary>
public sealed record PurchaseLine
{
    public required string PartName { get; init; }

    public required string PartNumbers { get; init; }

    public required string Supplier { get; init; }

    public required string Machine { get; init; }

    public required string Position { get; init; }

    public required string Site { get; init; }

    public required DateOnly OrderBy { get; init; }

    public required int DaysLeft { get; init; }
}

/// <summary>Writes a purchase request as a spreadsheet, its headings in French or English.</summary>
public interface IPurchaseWorkbook
{
    byte[] Write(IReadOnlyList<PurchaseLine> lines, string? language);
}

/// <summary>
/// US-P4-MNT-13: the chosen alerts as the lines of a request for the company's purchasing process. Reading only: the
/// order is recorded on each alert when its reference exists.
/// </summary>
public sealed class PurchaseRequests(AlertOperations alerts, ISiteDirectory sites)
{
    public const int MaxAlerts = 200;

    public static readonly Error SelectionInvalid =
        Error.Validation("maintenance.purchase_selection_invalid", $"Choose 1 to {MaxAlerts} alerts.");

    /// <summary>The lines, the most urgent first; an alert that is finished or not on the caller's sites is not found.</summary>
    public async Task<Result<IReadOnlyList<PurchaseLine>>> LinesAsync(IReadOnlyCollection<Guid> chosen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        var wanted = chosen.ToHashSet();
        if (wanted.Count is 0 or > MaxAlerts)
        {
            return SelectionInvalid;
        }

        var found = (await alerts.ListAsync(includeFinished: false, cancellationToken).ConfigureAwait(false))
            .Where(a => wanted.Contains(a.Id.Value))
            .ToList();
        if (found.Count != wanted.Count)
        {
            return AlertOperations.NotFound;
        }

        var names = (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.Id, s => s.Name);
        return Result.Success<IReadOnlyList<PurchaseLine>>([.. found.Select(a => LineOf(a.Figures, names))]);
    }

    private static PurchaseLine LineOf(AlertFigures figures, Dictionary<Guid, string> sites) => new()
    {
        PartName = figures.PartName,
        PartNumbers = string.Join(", ", figures.PartNumbers),
        Supplier = figures.Supplier ?? "",
        Machine = figures.AssetCode,
        Position = figures.Position,
        Site = sites.GetValueOrDefault(figures.SiteId, ""),
        OrderBy = figures.OrderBy,
        DaysLeft = figures.DaysLeft,
    };
}
