using System.Text.Json;
using System.Text.Json.Serialization;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>The company's daily closes (RLS) and the tickets of a site's day they total.</summary>
public interface IDailyCloseStore
{
    /// <summary>The tickets whose second pass falls in [<c>From</c>, <c>To</c>) at the site, each marked when its reversal is effective.</summary>
    Task<IReadOnlyList<DayTicket>> TicketsAsync(SiteDay day, CancellationToken cancellationToken);

    Task<DailyClose?> FindAsync(DailyCloseId id, CancellationToken cancellationToken);

    /// <summary>The close of the site's day, if it is closed.</summary>
    Task<DailyClose?> OfDayAsync(Guid siteId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="instant"/> falls on a day the site closed.</summary>
    Task<bool> ClosedAtAsync(Guid siteId, DateTimeOffset instant, CancellationToken cancellationToken);

    /// <summary>Adds the close with its event; false when the site's day is closed already.</summary>
    Task<bool> TryAddAsync(DailyClose close, CancellationToken cancellationToken);
}

/// <summary>A site's days on the site's clock (ADR-0051 §6: the day follows the site's time zone).</summary>
public sealed class SiteDays(ISiteDirectory sites, TimeProvider clock)
{
    public static readonly Error SiteUnknown = Error.NotFound("weighbridge.site_unknown", "No such site in this company.");

    /// <summary>The site's <paramref name="day"/> and the instants it covers, with the site's today; null for an unknown site.</summary>
    public async Task<(SiteDay Day, DateOnly Today)?> OfAsync(Guid siteId, DateOnly day, CancellationToken cancellationToken)
    {
        if (await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false) is not { } site)
        {
            return null;
        }

        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(site.TimeZone) ?? DateTimeZone.Utc;
        var date = new LocalDate(day.Year, day.Month, day.Day);
        var today = Instant.FromDateTimeOffset(clock.GetUtcNow()).InZone(zone).Date;
        var siteDay = new SiteDay
        {
            SiteId = siteId,
            Day = day,
            From = zone.AtStartOfDay(date).ToDateTimeOffset(),
            To = zone.AtStartOfDay(date.PlusDays(1)).ToDateTimeOffset(),
        };
        return (siteDay, new DateOnly(today.Year, today.Month, today.Day));
    }
}

/// <summary>A site's day as the desk reads it before closing it: its totals and their hash, its close if any, and the site's today.</summary>
public sealed record DaySummary
{
    public required SiteDay Day { get; init; }

    public required DateOnly Today { get; init; }

    public required DayTotals Totals { get; init; }

    public required string TotalsHash { get; init; }

    public DailyClose? Close { get; init; }
}

/// <summary>
/// The server's totals of a site's day (ADR-0051 §6): count and net per product and per customer, an effectively
/// reversed ticket taken out, and the hash the weighmaster's close signs (the canonical JSON hash Trust uses).
/// </summary>
public sealed class DayTotalsReading(IDailyCloseStore closes, SiteDays days)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The hash of the totals as JSON (camelCase), as the desk computes it over the totals it signs.</summary>
    public static string HashOf(DayTotals totals) => SignatureEnvelopes.PayloadHash(JsonSerializer.SerializeToElement(totals, Json));

    public async Task<Result<DaySummary>> SummaryAsync(Guid siteId, DateOnly day, CancellationToken cancellationToken)
    {
        if (await days.OfAsync(siteId, day, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return SiteDays.SiteUnknown;
        }

        var (siteDay, today) = found;
        var totals = DayTotals.Of([.. await closes.TicketsAsync(siteDay, cancellationToken).ConfigureAwait(false)]);
        return new DaySummary
        {
            Day = siteDay,
            Today = today,
            Totals = totals,
            TotalsHash = HashOf(totals),
            Close = await closes.OfDayAsync(siteId, day, cancellationToken).ConfigureAwait(false),
        };
    }
}

/// <summary>The close record a weighmaster signs at the desk (ADR-0051 §6): its ID, the site's day, the totals read and their hash.</summary>
public sealed record DailyCloseRecord
{
    /// <summary>The record type the envelope names (version 1).</summary>
    public const string Type = "weighbridge.daily_close";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid CloseId { get; init; }

    public required DateOnly Day { get; init; }

    public required DayTotals Totals { get; init; }

    public required string TotalsHash { get; init; }

    /// <summary>The record when it has exactly this shape and its totals hash to <see cref="TotalsHash"/>, else null.</summary>
    public static DailyCloseRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<DailyCloseRecord>(Strict) : null;
            return record is not null && SignatureEnvelopes.PayloadHash(json.GetProperty("totals")) == record.TotalsHash ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The portal's read of a day's close (ADR-0051 §6): only of the reader's sites; another site's day reads as not closed.</summary>
public sealed class DayCloseReading(IDailyCloseStore closes, Karry.BuildingBlocks.Authorization.ICallerAccess caller)
{
    public async Task<DailyClose?> OfDayAsync(Guid siteId, DateOnly day, CancellationToken cancellationToken) =>
        caller.Current.ScopeOf(WeighbridgePermissions.TicketsRead).CoversSite(siteId)
            ? await closes.OfDayAsync(siteId, day, cancellationToken).ConfigureAwait(false)
            : null;
}

/// <summary>What closing a day reads and writes: the day's totals, the closes, and the signed record's evidence.</summary>
public sealed record DayCloseServices(DayTotalsReading Reading, IDailyCloseStore Closes, ITicketStore Tickets, TicketEvidence Evidence);

/// <summary>
/// <c>weighbridge.day.close.v1</c> (ADR-0051 §6, TC-P3-WB-022): a weighmaster's signed close of the desk's site's day.
/// The desk reads the server's totals online and signs them; the close is stored when they are still the server's, once
/// per site and day, never before the day starts. A command sent again stores nothing new.
/// </summary>
public sealed class CloseDay(DayCloseServices services, ITenantContext tenant, TimeProvider clock) : ISyncCommandHandler
{
    public const string Name = "weighbridge.day.close.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("weighbridge.close_invalid", Retryable: false);

    /// <summary>Another signed record already has this close's ID.</summary>
    public static readonly HandlerOutcome.Rejected CloseExists = new("weighbridge.close_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Signed(command.Payload) is not { } signed)
        {
            return Invalid;
        }

        await services.Tickets.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await services.Closes.FindAsync(new DailyCloseId(signed.Record.CloseId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == signed.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : CloseExists;
        }

        var refused = await services.Evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false);
        return refused ?? await ClosedAsync(command, signed, cancellationToken).ConfigureAwait(false);
    }

    private static SignedClose? Signed(JsonElement payload)
    {
        if (!payload.TryGetProperty("record", out var json) || DailyCloseRecord.Read(json) is not { } record)
        {
            return null;
        }

        var (signed, problem) = SignedPayloads.Read(payload, new SignedRecordKey(DailyCloseRecord.Type, record.CloseId, 1));
        return problem == SignedPayloadProblem.None ? new SignedClose(record, signed!) : null;
    }

    /// <summary>The day's totals read again: the close is stored when they are what the weighmaster signed.</summary>
    private async Task<HandlerOutcome> ClosedAsync(VerifiedCommand command, SignedClose signed, CancellationToken cancellationToken)
    {
        var summary = await services.Reading.SummaryAsync(command.SiteId, signed.Record.Day, cancellationToken).ConfigureAwait(false);
        if (!summary.IsSuccess)
        {
            return new HandlerOutcome.Rejected(summary.Error.Code, Retryable: false);
        }

        if (Problem(summary.Value, signed.Record) is { } problem)
        {
            return new HandlerOutcome.Rejected(problem.Code, Retryable: false);
        }

        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var close = DailyClose.Close(clock, company, signed.Request(command, summary.Value.Day));
        var added = await services.Closes.TryAddAsync(close, cancellationToken).ConfigureAwait(false);
        return added ? new HandlerOutcome.Accepted(close.Id.Value) : new HandlerOutcome.Rejected(DailyCloseRules.DayClosed.Code, Retryable: false);
    }

    private static Error? Problem(DaySummary summary, DailyCloseRecord record)
    {
        if (summary.Close is not null)
        {
            return DailyCloseRules.DayClosed;
        }

        return DailyCloseRules.DayProblem(summary.Day, summary.Today) ?? (summary.TotalsHash == record.TotalsHash ? null : DailyCloseRules.TotalsChanged);
    }

    /// <summary>A close record with its signed payload; the envelope's members are read once Trust's rules are known to hold.</summary>
    private sealed record SignedClose(DailyCloseRecord Record, SignedPayload Payload)
    {
        public Guid EnvelopeId =>
            Payload.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

        public CloseRequest Request(VerifiedCommand command, SiteDay day) => new()
        {
            Id = new DailyCloseId(Record.CloseId),
            Day = day,
            Totals = Record.Totals,
            TotalsHash = Record.TotalsHash,
            Weighmaster = Guid.Parse(Payload.Envelope.GetProperty("signer").GetProperty("userId").GetString()!),
            DeviceId = command.DeviceId,
            EnvelopeId = EnvelopeId,
            CommandId = command.CommandId,
            RecordHash = Payload.Envelope.GetProperty("payloadHash").GetString()!,
        };
    }
}
