using System.Globalization;
using System.Text.RegularExpressions;

namespace Karry.Modules.Sync.Domain;

/// <summary>The rules of an upload (ADR-0028 §6): command shape, duplicates and the gap-free sequence of a device.</summary>
public static partial class InboxRules
{
    public const int MaxCommands = 100;

    /// <summary>The largest canonical command, in UTF-8 bytes.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public const int TypeMaxLength = 100;

    public const string SignatureInvalid = "sync.signature_invalid";

    /// <summary>
    /// A command whose sequence is past the next expected one, before P2.1 slice 2. Gaps are now held as waiting; the code
    /// stays reserved so an old answer is never reused with another meaning.
    /// </summary>
    public const string SequenceGap = "sync.sequence_gap";

    /// <summary>A new command with a sequence number another command already holds.</summary>
    public const string SequenceReused = "sync.sequence_reused";

    /// <summary>No handler for the command's type (an app newer than the server): kept, and handled when sent again after an update.</summary>
    public const string TypeUnknown = "sync.type_unknown";

    /// <summary>More than <see cref="MaxWaiting"/> commands would wait for an earlier number: send the missing ones first (threat T-12).</summary>
    public const string TooFarAhead = "sync.too_far_ahead";

    /// <summary>The most commands of one device waiting for an earlier number.</summary>
    public const int MaxWaiting = 500;

    /// <summary>The most missing numbers listed in one answer; the tablet asks again after sending them.</summary>
    public const int MaxMissingListed = 100;

    /// <summary>The handler failed; nothing of the command was kept, and sending it again is safe.</summary>
    public const string HandlerFailed = "sync.handler_failed";

    /// <summary>A versioned dotted name, e.g. <c>production.trip_recorded.v1</c>.</summary>
    public static bool IsCommandType(string? type) => type is not null && type.Length <= TypeMaxLength && CommandTypePattern().IsMatch(type);

    /// <summary>A UUIDv7 in its lowercase text form, the only form a tablet sends (so the signed text is unambiguous).</summary>
    public static bool TryParseCommandId(string? text, out CommandId id)
    {
        id = default;
        if (text is null || !LowercaseUuidPattern().IsMatch(text) || !Guid.TryParseExact(text, "D", out var value) || value.Version != 7)
        {
            return false;
        }

        id = new CommandId(value);
        return true;
    }

    /// <summary>An ISO 8601 date and time with an explicit offset (<c>Z</c> from <c>toISOString()</c>).</summary>
    public static bool TryParseDeviceTime(string? text, out DateTimeOffset at)
    {
        at = default;
        return text is not null && DeviceTimePattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    /// <summary>
    /// Decides each command in batch order (ADR-0031 §2, §4), given the device's last received sequence, the IDs already
    /// stored and the commands already waiting for an earlier number. A known ID is a duplicate (or still waiting); else
    /// a valid signature is required. The next number goes to <paramref name="handle"/>; a number further on is held
    /// as waiting (at most <see cref="MaxWaiting"/> per device), and handled as soon as the numbers before it are in,
    /// in the same request. Only a stored command advances the sequence.
    /// </summary>
    public static async Task<UploadPlan> DecideAsync(
        long lastSequence, IReadOnlySet<CommandId> stored, IReadOnlyCollection<UploadCandidate> waiting, IEnumerable<UploadCandidate> commands,
        Func<UploadCandidate, Task<UploadDecision>> handle)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(handle);
        var decider = new UploadDecider(lastSequence, stored, waiting, handle);
        var index = -1;
        foreach (var listed in commands)
        {
            await decider.DecideAsync(listed with { Index = ++index }).ConfigureAwait(false);
        }

        return decider.Plan();
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+\\.v[1-9][0-9]*$")]
    private static partial Regex CommandTypePattern();

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex LowercaseUuidPattern();

    [GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(\\.\\d{1,7})?(Z|[+-]\\d{2}:\\d{2})$")]
    private static partial Regex DeviceTimePattern();
}
