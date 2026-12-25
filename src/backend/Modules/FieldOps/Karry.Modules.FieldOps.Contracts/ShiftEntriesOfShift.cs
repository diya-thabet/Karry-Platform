namespace Karry.Modules.FieldOps.Contracts;

/// <summary>
/// One entry of a shift as a document prints it (the shift report, ADR-0040): its current version's machine, operator,
/// meter kind (<c>hours</c>, <c>km</c>, …), start and end, status (<c>open</c>, <c>closed</c>), flags, the signature
/// envelope and its tablet, and the controller who corrected it, if one did. Δ is <c>EndValue − StartValue</c>.
/// </summary>
public sealed record ShiftReportEntry
{
    public required Guid RootId { get; init; }

    public required int Version { get; init; }

    public required Guid AssetId { get; init; }

    public required Guid OperatorId { get; init; }

    public required string MeterKind { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required decimal StartValue { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public decimal? EndValue { get; init; }

    public required string Status { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid EnvelopeId { get; init; }

    public string? CorrectedBy { get; init; }

    public bool Estimated { get; init; }

    /// <summary>The tablet that signed the entry: its evidence (the signature image) is stored under that tablet's key.</summary>
    public Guid DeviceId { get; init; }
}

/// <summary>The current company's entries of one shift on one site (RLS), oldest start first.</summary>
public interface IShiftEntriesOfShift
{
    /// <summary>At most <see cref="MaxEntries"/>; a shift with more is refused by the caller rather than printed short.</summary>
    Task<IReadOnlyList<ShiftReportEntry>> OfShiftAsync(Guid siteId, DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken);

    public const int MaxEntries = 2000;
}
