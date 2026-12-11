using Karry.SharedKernel.Tenancy;
using static Karry.Host.IntegrationTests.ReportFiguresTests;

namespace Karry.Host.IntegrationTests;

/// <summary>One company's rows around March 2026, written straight into the tables (see <see cref="ReportFiguresTests"/>).</summary>
internal sealed class ReportBooks(SyncHost host, TenantId company)
{
    private static readonly Guid[] Sites = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    public async Task WriteAsync()
    {
        await FlagsAsync();
        await CasesAsync();
        await ReversalsAsync();
        await EnvelopesAsync();
        await ReviewsAsync();
    }

    private async Task FlagsAsync()
    {
        // Four opened in March (one with no site); closed in March: two through a case, one on re-evaluation.
        await FlagAsync(new Flag(Sites[0], new Span(Before, null), Closing.Open));
        await FlagAsync(new Flag(Sites[0], new Span(First, Middle), Closing.ByCase));
        await FlagAsync(new Flag(Sites[1], new Span(Middle, Last), Closing.ByCase));
        await FlagAsync(new Flag(Sites[2], new Span(Middle, Middle), Closing.JudgedAgain));
        await FlagAsync(new Flag(null, new Span(Last, After), Closing.ByCase));
        await FlagAsync(new Flag(Sites[2], new Span(After, null), Closing.Open));
    }

    private Task FlagAsync(Flag flag) => host.ExecuteAsync(
        "INSERT INTO integrity.flags (id, tenant_id, rule, severity, subject_type, subject_id, key, site_id, related, evidence, details, opened_at, closed_at, close_reason) "
        + "VALUES (gen_random_uuid(), $1, 'RULE-FO-01', 'high', 'meter', gen_random_uuid(), 'k', $2, '[]', '[]', '{}', $3, $4, $5)",
        company.Value,
        (object?)flag.Site ?? DBNull.Value,
        flag.Span.Start,
        (object?)flag.Span.End ?? DBNull.Value,
        flag.Closing switch { Closing.ByCase => "case:confirmed", Closing.JudgedAgain => "re_evaluated", _ => DBNull.Value });

    private async Task CasesAsync()
    {
        foreach (var resolved in new[] { Before, First, Last, After })
        {
            await host.ExecuteAsync(
                "INSERT INTO integrity.cases (id, tenant_id, site_id, title, opened_at, resolved_at, resolved_by, resolution, resolution_comment) "
                + "VALUES (gen_random_uuid(), $1, $2, 'Case', $3, $4, 'someone', 'confirmed', 'What happened')",
                company.Value, Sites[0], Before, resolved);
        }
    }

    private async Task ReversalsAsync()
    {
        // Counted by when they took effect: asked before March and decided in it counts; still pending does not.
        // Only reversals are counted, so their tickets are not written (the test class has a database of its own).
        await host.ExecuteAsync("ALTER TABLE weighbridge.ticket_reversals DROP CONSTRAINT IF EXISTS fk_ticket_reversals_scale_tickets");
        await ReversalAsync(new Span(Before, First));
        await ReversalAsync(new Span(Middle, Middle));
        await ReversalAsync(new Span(Last, Last));
        await ReversalAsync(new Span(Middle, After));
        await ReversalAsync(new Span(Middle, null));
    }

    /// <summary>In effect from the span's end; still pending without one.</summary>
    private Task ReversalAsync(Span span) => host.ExecuteAsync(
        "INSERT INTO weighbridge.ticket_reversals (id, tenant_id, site_id, device_id, ticket_id, reason, weighmaster, envelope_id, command_id, record_hash, requested_at, decided_at, status) "
        + "VALUES (gen_random_uuid(), $1, $2, gen_random_uuid(), gen_random_uuid(), 'Wrong truck', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:a1', $3, $4, $5)",
        company.Value, Sites[1], span.Start, (object?)span.End ?? DBNull.Value, span.End is null ? "Pending" : "Effective");

    private async Task EnvelopesAsync()
    {
        // Three records in March, one of them signed twice; one before and one after.
        var twice = Guid.NewGuid();
        foreach (var signed in new[] { new Signed(twice, First), new Signed(twice, First), new Signed(Guid.NewGuid(), Middle), new Signed(Guid.NewGuid(), Last), new Signed(Guid.NewGuid(), Before), new Signed(Guid.NewGuid(), After) })
        {
            await host.ExecuteAsync(
                "INSERT INTO audit.signature_envelopes (envelope_id, tenant_id, record_type, record_id, record_version, envelope_hash, canonical, device_id, device_signature, command_id, received_at) "
                + "VALUES (gen_random_uuid(), $1, 'fuel.dip', $2, 1, 'sha256:' || repeat('a', 64), '{}', gen_random_uuid(), repeat('A', 86), gen_random_uuid(), $3)",
                company.Value, signed.Record, signed.At);
        }
    }

    private async Task ReviewsAsync()
    {
        // Decided in March after 2, 5 and 30 hours; one decided in April still waits at the end of March; one was
        // approved by the policy, which is neither a person's wait nor waiting.
        await ReviewAsync(new Review(new Span(Middle, Middle.AddHours(2)), Decision.approve));
        await ReviewAsync(new Review(new Span(Middle, Middle.AddHours(5)), Decision.reject));
        await ReviewAsync(new Review(new Span(First.AddHours(-20), First.AddHours(10)), Decision.approve));
        await ReviewAsync(new Review(new Span(Last, After.AddHours(1)), Decision.approve));
        await ReviewAsync(new Review(new Span(Middle, Middle), Decision.auto_approve));
    }

    private async Task ReviewAsync(Review review)
    {
        var item = Guid.NewGuid();
        await host.ExecuteAsync(
            "INSERT INTO verification.review_items (id, tenant_id, record_type, record_id, record_version, record_hash, site_id, produced_by, covered_from, flags, status, created_at, due_at) "
            + "VALUES ($1, $2, 'fieldops.shift_entry', gen_random_uuid(), 1, 'sha256:a1', $3, gen_random_uuid(), $4, '[]', 'pending', $4, $4)",
            item, company.Value, Sites[2], review.Span.Start);
        await host.ExecuteAsync(
            "INSERT INTO verification.review_actions (id, tenant_id, item_id, kind, record_hash, at) VALUES (gen_random_uuid(), $1, $2, $3, 'sha256:a1', $4)",
            company.Value, item, review.Decision.ToString(), review.Span.End!);
    }

    /// <summary>When a row starts and, if it does, ends.</summary>
    private sealed record Span(DateTimeOffset Start, DateTimeOffset? End);

    private sealed record Flag(Guid? Site, Span Span, Closing Closing);

    private sealed record Signed(Guid Record, DateTimeOffset At);

    private sealed record Review(Span Span, Decision Decision);

    private enum Closing
    {
        Open,
        ByCase,
        JudgedAgain,
    }

#pragma warning disable SA1300, CA1707 // the names are the kinds as stored
    private enum Decision
    {
        approve,
        reject,
        auto_approve,
    }
#pragma warning restore SA1300, CA1707
}
