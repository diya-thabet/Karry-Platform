
namespace Karry.Modules.Sync.Domain;

/// <summary>
/// One upload's decisions (ADR-0031 §2, §4), command by command: the device's last stored number, the commands held for
/// an earlier number, and what was answered. See <see cref="InboxRules.DecideAsync"/>.
/// </summary>
internal sealed class UploadDecider
{
    private readonly IReadOnlySet<CommandId> stored;
    private readonly Func<UploadCandidate, Task<UploadDecision>> handle;
    private readonly HashSet<CommandId> accepted = [];
    private readonly SortedDictionary<long, UploadCandidate> held = [];
    private readonly HashSet<CommandId> heldIds;
    private readonly List<UploadDecision> decisions = [];
    private readonly List<UploadDecision> promoted = [];
    private readonly Dictionary<CommandId, UploadDecision> finals = [];
    private long lastSequence;

    public UploadDecider(long lastSequence, IReadOnlySet<CommandId> stored, IReadOnlyCollection<UploadCandidate> waiting, Func<UploadCandidate, Task<UploadDecision>> handle)
    {
        this.lastSequence = lastSequence;
        this.stored = stored;
        this.handle = handle;
        foreach (var command in waiting.Where(w => w.Sequence > lastSequence && !stored.Contains(w.Id)))
        {
            held.TryAdd(command.Sequence, command);
        }

        heldIds = [.. held.Values.Select(h => h.Id)];
    }

    /// <summary>The command's answer: decided at once, or handled when it is the next number (and the held ones that follow it).</summary>
    public async Task DecideAsync(UploadCandidate command)
    {
        if (Immediate(command) is { } decision)
        {
            decisions.Add(decision);
            return;
        }

        var handled = await handle(command).ConfigureAwait(false);
        decisions.Add(handled);
        if (handled.Stored)
        {
            Advance(command);
            await DrainAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The answer that needs no handler: a known ID is a duplicate (or still waiting); a bad signature or a number
    /// already taken is refused; a number further on is held as waiting (at most <see cref="InboxRules.MaxWaiting"/>).
    /// Null for the next number, which is handled.
    /// </summary>
    private UploadDecision? Immediate(UploadCandidate command)
    {
        if (stored.Contains(command.Id) || accepted.Contains(command.Id))
        {
            return new UploadDecision(command.Id, UploadOutcome.Duplicate, null);
        }

        if (heldIds.Contains(command.Id))
        {
            return new UploadDecision(command.Id, UploadOutcome.Waiting, null);
        }

        if (!command.SignatureValid)
        {
            return UploadDecision.Rejected(command.Id, InboxRules.SignatureInvalid, retryable: false);
        }

        if (command.Sequence <= lastSequence || held.ContainsKey(command.Sequence))
        {
            return UploadDecision.Rejected(command.Id, InboxRules.SequenceReused, retryable: false);
        }

        return command.Sequence > lastSequence + 1 ? Hold(command) : null;
    }

    private UploadDecision Hold(UploadCandidate command)
    {
        if (held.Count >= InboxRules.MaxWaiting)
        {
            return UploadDecision.Rejected(command.Id, InboxRules.TooFarAhead, retryable: true);
        }

        held.Add(command.Sequence, command);
        heldIds.Add(command.Id);
        return new UploadDecision(command.Id, UploadOutcome.Waiting, null);
    }

    /// <summary>The commands held for the numbers just reached, in order; one that is not stored stops the run.</summary>
    private async Task DrainAsync()
    {
        while (held.TryGetValue(lastSequence + 1, out var next))
        {
            var decision = await handle(next).ConfigureAwait(false);
            Answer(next, decision);
            if (!decision.Stored)
            {
                Release(next);
                return;
            }

            held.Remove(next.Sequence);
            Advance(next);
        }
    }

    /// <summary>A held command's answer: in place of its "waiting" when it came in this batch, else as a promoted earlier one.</summary>
    private void Answer(UploadCandidate next, UploadDecision decision)
    {
        finals[next.Id] = decision;
        if (next.Index >= 0)
        {
            decisions[next.Index] = decision;
        }
        else
        {
            promoted.Add(decision);
        }
    }

    /// <summary>Sent in this batch and answered rejected: not kept as waiting, the tablet sends it again.</summary>
    private void Release(UploadCandidate next)
    {
        if (next.Index < 0)
        {
            return;
        }

        held.Remove(next.Sequence);
        heldIds.Remove(next.Id);
    }

    /// <summary>A stored command advances the device's sequence.</summary>
    private void Advance(UploadCandidate command)
    {
        lastSequence = command.Sequence;
        accepted.Add(command.Id);
    }

    /// <summary>The numbers the tablet must send again (before the highest held one, at most <see cref="InboxRules.MaxMissingListed"/>).</summary>
    private List<long> Missing()
    {
        var missing = new List<long>();
        if (held.Count == 0)
        {
            return missing;
        }

        var highest = held.Keys.Max();
        for (var n = lastSequence + 1; n < highest && missing.Count < InboxRules.MaxMissingListed; n++)
        {
            if (!held.ContainsKey(n))
            {
                missing.Add(n);
            }
        }

        return missing;
    }

    /// <summary>The batch's answers: a command answered "waiting" earlier in the batch may have been handled since, so its final answer replaces it.</summary>
    public UploadPlan Plan()
    {
        var answered = decisions.Select(d => d.Outcome == UploadOutcome.Waiting && finals.TryGetValue(d.Id, out var final) ? final : d).ToList();
        return new UploadPlan(answered, lastSequence, Missing(), [.. held.Values.Where(h => h.Index >= 0)], promoted);
    }
}
