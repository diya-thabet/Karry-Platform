using System.Globalization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Assets.Domain;

/// <summary>Meter rules (US-P1-AST-03): readings up to 9,999,999.9 with one decimal (tenths of an hour or of a kilometre).</summary>
public static class MeterRules
{
    public const decimal MaxValue = 9_999_999.9m;
    public const int Decimals = 1;

    /// <summary>A device clock a little ahead of the server is not a reading from the future.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public static readonly Error KindInvalid = Error.Validation("assets.meter_kind_invalid", "A meter counts hours or km.");

    public static readonly Error StatusInvalid = Error.Validation("assets.meter_status_invalid", "The status is ok or failed.");

    public static readonly Error ReadInFuture = Error.Validation("assets.reading_in_future", "A reading cannot be dated in the future.");

    public static readonly Error NotCounting = Error.Conflict("assets.meter_not_counting", "This meter is failed or replaced; it takes no reading.");

    public static readonly Error EventOccurredAtMissing = Error.Validation("assets.meter_event_time", "Say when it happened.");

    public static readonly Error NotFailed = Error.Conflict("assets.meter_not_failed", "Only a failed meter is repaired.");

    public static readonly Error EventKindInvalid = Error.Validation("assets.meter_event_invalid", "The event is replaced, reset, failed or repaired.");

    public static readonly Error EventValuesMissing = Error.Validation(
        "assets.meter_event_values", "Replaced and reset need the value before and after; repaired needs the value read at the repair.");

    public const int MinReason = 10;
    public const int MaxReason = 500;
    public const int MaxPhotos = 5;

    public static readonly Error EventReasonInvalid = Error.Validation("assets.meter_event_reason", $"Say why, in {MinReason} to {MaxReason} characters.");

    public static readonly Error EventPhotosInvalid = Error.Validation("assets.meter_event_photos", $"One to {MaxPhotos} different photos, as sha256 references.");

    public static Error? EventReason(string? reason) =>
        reason?.Trim() is { Length: >= MinReason and <= MaxReason } ? null : EventReasonInvalid;

    public static Error? EventPhotos(IReadOnlyList<string>? photos) =>
        photos is { Count: >= 1 and <= MaxPhotos } && photos.All(IsPhotoReference) && photos.Distinct(StringComparer.Ordinal).Count() == photos.Count ? null : EventPhotosInvalid;

    /// <summary><c>sha256:</c> and 64 lowercase hex digits, as evidence is named everywhere.</summary>
    public static bool IsPhotoReference(string? reference) =>
        reference is { Length: 71 } && reference.StartsWith("sha256:", StringComparison.Ordinal) && reference.AsSpan(7).IndexOfAnyExcept(LowerHex) < 0;

    private static readonly System.Buffers.SearchValues<char> LowerHex = System.Buffers.SearchValues.Create("0123456789abcdef");

    public static Result<MeterEventKind> EventKind(string? kind) => kind switch
    {
        "replaced" => MeterEventKind.Replaced,
        "reset" => MeterEventKind.Reset,
        "failed" => MeterEventKind.Failed,
        "repaired" => MeterEventKind.Repaired,
        _ => EventKindInvalid,
    };

    public static string EventKindCode(MeterEventKind kind) => kind switch
    {
        MeterEventKind.Replaced => "replaced",
        MeterEventKind.Reset => "reset",
        MeterEventKind.Failed => "failed",
        MeterEventKind.Repaired => "repaired",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static readonly Error ReplacementLater = Error.BusinessRule(
        "assets.meter_replacement_unavailable", "Replacing a meter (a new one with an offset) comes with field operations.");

    public static Error ValueInvalid { get; } = Error.Validation(
        "assets.reading_invalid", $"A reading is from 0 to {MaxValue.ToString(CultureInfo.InvariantCulture)} with at most {Decimals} decimal.");

    public static Error ReadBeforeLast(DateTimeOffset last) =>
        Error.Validation("assets.reading_before_last", "A reading cannot be dated before the meter's last reading.").With("lastReadAt", last.ToString("O", CultureInfo.InvariantCulture));

    public static Error Decreased(decimal last) =>
        Error.Validation("assets.reading_decreased", "A meter never goes back: the reading is below the last one.").With("lastValue", last.ToString(CultureInfo.InvariantCulture));

    public static Error InstalledOnInvalid(DateOnly today) =>
        Error.Validation("assets.installed_on_invalid", $"The installation date is from {AssetRules.FirstYear}-01-01 to today.")
            .With("today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>The error of an out-of-range value, or null.</summary>
    public static Error? Value(decimal value) => value < 0m || value > MaxValue || decimal.Round(value, Decimals) != value ? ValueInvalid : null;

    public static Result<MeterKind> Kind(string? kind) => kind switch
    {
        "hours" => MeterKind.Hours,
        "km" => MeterKind.Km,
        _ => KindInvalid,
    };

    public static Result<MeterStatus> Status(string? status) => status switch
    {
        "ok" => MeterStatus.Ok,
        "failed" => MeterStatus.Failed,
        "replaced" => MeterStatus.Replaced,
        _ => StatusInvalid,
    };

    public static string StatusCode(MeterStatus status) => status switch
    {
        MeterStatus.Ok => "ok",
        MeterStatus.Failed => "failed",
        MeterStatus.Replaced => "replaced",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>The unit a meter of this kind counts in (units engine codes).</summary>
    public static string UnitCode(MeterKind kind) => kind switch
    {
        MeterKind.Hours => "h",
        MeterKind.Km => "km",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
