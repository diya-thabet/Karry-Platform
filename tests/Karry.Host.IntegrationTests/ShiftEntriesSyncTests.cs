using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P2.4 "done when" (ADR-0034): generated shifts go through the whole sync pipeline, signed by a real enrolled tablet
/// (commands and envelopes), and read back from the portal's API with the right shift and Δ, flagged exactly where
/// the generator planted an anomaly. The fixture is <c>tests/vectors/generated-shifts.json</c>, from
/// <c>python3 tools/demo/generate_shifts.py --seed 12 --sites 1 --assets 1 --days 6 --anomaly-rate 0.3
/// --anomalies continuity_gap,negative_delta,oversized_delta,missing_end --replacement-rate 0</c>; its days are moved
/// to just after the test clock so the machine is on the site by then.
/// </summary>
[Trait("Story", "US-P2-FO-01")]
public sealed class ShiftEntriesSyncTests(SyncHost host) : IClassFixture<SyncHost>
{
    private static readonly JsonElement Generated =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "generated-shifts.json"))).RootElement;

    /// <summary>What the server flags for each anomaly the generator plants (the others are P2.7 rules).</summary>
    private static readonly Dictionary<string, string?> FlagOf = new(StringComparer.Ordinal)
    {
        ["continuity_gap"] = "RULE-FO-01",
        ["negative_delta"] = "RULE-FO-02",
        ["oversized_delta"] = "RULE-FO-02",
        ["missing_end"] = null,
    };

    /// <summary>The site's three eights, on its own clock (Africa/Tunis, UTC+1): the generator's UTC times fall inside them.</summary>
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, string> ShiftCodeOf = new(StringComparer.Ordinal) { ["morning"] = "M", ["afternoon"] = "A", ["night"] = "N" };

    [Fact]
    [Trait("TestCase", "TC-P2-FO-001")]
    [Trait("TestCase", "TC-P2-FO-005")]
    public async Task Generated_shifts_load_through_the_sync_pipeline_and_read_back_with_the_right_shift_delta_and_flags()
    {
        var company = await host.CompanyAsync("shifts");
        var machine = Machine.Of(Generated.GetProperty("assets")[0]);
        var today = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime);
        var shift = today.AddDays(2).DayNumber - DateOnly.Parse(Generated.GetProperty("meta").GetProperty("start").GetString()!, CultureInfo.InvariantCulture).DayNumber;
        await SeedSiteAsync(company, machine, today);
        using var tablet = await host.TabletAsync(company);

        await UploadAsync(tablet, Commands(tablet, machine, shift));

        var stored = await StoredAsync(company);
        stored.Should().HaveCount(Generated.GetProperty("entries").GetArrayLength());
        foreach (var entry in Generated.GetProperty("entries").EnumerateArray())
        {
            Compare(stored[entry.GetProperty("id").GetGuid()], entry, shift);
        }
    }

    /// <summary>The generated machine: its ID, a meter for it and what the meter starts at.</summary>
    private sealed record Machine(Guid Id, Guid Meter, string Initial)
    {
        public static Machine Of(JsonElement asset) =>
            new(asset.GetProperty("id").GetGuid(), Guid.CreateVersion7(), asset.GetProperty("meter").GetProperty("initial").GetString()!);
    }

    /// <summary>The end of a generated entry, unless the generator left it out.</summary>
    private static JsonElement? EndOf(JsonElement entry) =>
        entry.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Object ? end : null;

    /// <summary>Every generated start, and end where there is one, signed by the tablet in one sequence.</summary>
    private static List<JsonObject> Commands(TestTablet tablet, Machine machine, int shift)
    {
        var commands = new List<JsonObject>();
        foreach (var entry in Generated.GetProperty("entries").EnumerateArray())
        {
            var operatorId = entry.GetProperty("operatorId").GetGuid();
            commands.Add(SignedEntries.Command(tablet, commands.Count + 1, "fieldops.shift_entry.start.v1", 1, operatorId, StartRecord(entry, machine, shift)));
            if (EndOf(entry) is { } end)
            {
                commands.Add(SignedEntries.Command(tablet, commands.Count + 1, "fieldops.shift_entry.end.v1", 2, operatorId, EndRecord(entry, end, shift)));
            }
        }

        return commands;
    }

    private static JsonObject StartRecord(JsonElement entry, Machine machine, int shift) => new()
    {
        ["rootId"] = entry.GetProperty("id").GetString(),
        ["version"] = 1,
        ["assetId"] = machine.Id.ToString(),
        ["meterId"] = machine.Meter.ToString(),
        ["startedAt"] = Moved(entry.GetProperty("start").GetProperty("at"), shift),
        ["startValue"] = entry.GetProperty("start").GetProperty("reading").GetString(),
        ["fuelStartPercent"] = 75,
        ["startPhoto"] = entry.GetProperty("start").GetProperty("photo").GetString(),
    };

    private static JsonObject EndRecord(JsonElement entry, JsonElement end, int shift) => new()
    {
        ["rootId"] = entry.GetProperty("id").GetString(),
        ["version"] = 2,
        ["endedAt"] = Moved(end.GetProperty("at"), shift),
        ["endValue"] = end.GetProperty("reading").GetString(),
        ["fuelEndPercent"] = 40,
        ["endPhoto"] = end.GetProperty("photo").GetString(),
    };

    private static async Task UploadAsync(TestTablet tablet, List<JsonObject> commands)
    {
        var upload = await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands });
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync(Ct));
        var receipt = await upload.Content.ReadFromJsonAsync<JsonElement>(Ct);
        receipt.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "accepted" || s == "conflict",
            "every signed fact is stored, flagged or not: " + receipt);
    }

    /// <summary>The site's entries as the portal reads them, by ID.</summary>
    private async Task<Dictionary<Guid, JsonElement>> StoredAsync(Company company)
    {
        var read = await host.SendAsync(HttpMethod.Get, $"/api/v1/fieldops/entries?siteId={company.North}&limit=200", host.Admin(company));
        read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Ct));
        return (await read.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetGuid());
    }

    private static void Compare(JsonElement got, JsonElement entry, int shift)
    {
        var because = $"entry {entry.GetProperty("id")} ({entry.GetProperty("date")} {entry.GetProperty("shift")})";
        got.GetProperty("shift").GetProperty("code").GetString().Should().Be(ShiftCodeOf[entry.GetProperty("shift").GetString()!], because);
        got.GetProperty("shift").GetProperty("date").GetString().Should()
            .Be(DateOnly.Parse(entry.GetProperty("date").GetString()!, CultureInfo.InvariantCulture).AddDays(shift).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), because);
        got.GetProperty("unit").GetString().Should().Be("h");
        got.GetProperty("operatorId").GetGuid().Should().Be(entry.GetProperty("operatorId").GetGuid(), "the operator is the envelope's signer");
        var end = EndOf(entry);
        got.GetProperty("status").GetString().Should().Be(end is null ? "open" : "closed", because);
        if (end is { } ended)
        {
            got.GetProperty("usage").GetDecimal().Should().Be(Reading(ended) - Reading(entry.GetProperty("start")), because);
        }

        var expected = entry.GetProperty("expected_flags").EnumerateArray().Select(f => FlagOf[f.GetString()!]).OfType<string>().ToHashSet();
        got.GetProperty("flags").EnumerateArray().Select(f => f.GetString()!).ToHashSet().Should().BeEquivalentTo(expected, because);
    }

    private static decimal Reading(JsonElement end) => decimal.Parse(end.GetProperty("reading").GetString()!, CultureInfo.InvariantCulture);

    /// <summary>A generator instant moved by whole days, as the record writes it.</summary>
    private static string Moved(JsonElement instant, int days) =>
        DateTimeOffset.Parse(instant.GetString()!, CultureInfo.InvariantCulture).AddDays(days).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The site's three eights from today, and the generated machine with its hour meter on the site since now.</summary>
    private async Task SeedSiteAsync(Company company, Machine machine, DateOnly today)
    {
        await host.ExecuteAsync(
            """
            INSERT INTO organization.shift_patterns (id, tenant_id, site_id, effective_from, shifts, created_at, changed_at)
            VALUES (gen_random_uuid(), $1, $2, $3, '[{"Code":"M","Name":"Matin","Start":"06:00","End":"14:00","Days":["mon","tue","wed","thu","fri","sat","sun"]},
              {"Code":"A","Name":"Après-midi","Start":"14:00","End":"22:00","Days":["mon","tue","wed","thu","fri","sat","sun"]},
              {"Code":"N","Name":"Nuit","Start":"22:00","End":"06:00","Days":["mon","tue","wed","thu","fri","sat","sun"]}]', now(), now())
            """, company.Id, company.North, today);
        await host.ExecuteAsync(
            """
            WITH asset AS (
              INSERT INTO assets.assets (id, tenant_id, code, name, type, make, model, site_id, status, label_token, created_at, changed_at)
              VALUES ($1, $2, 'S1-A01', 'Machine S1-A01', 'excavator', 'Caterpillar', '336', $3, 'Active', $4, now(), now())
              RETURNING id, tenant_id, site_id)
            INSERT INTO assets.site_assignments (tenant_id, asset_id, site_id, "from") SELECT tenant_id, id, site_id, now() FROM asset
            """, machine.Id, company.Id, company.North, $"GEN{machine.Id:N}"[..26].ToUpperInvariant());
        await host.ExecuteAsync(
            """
            INSERT INTO assets.meters (id, tenant_id, asset_id, kind, initial_reading, installed_on, status, "offset", last_value, last_read_at, created_at, changed_at)
            VALUES ($1, $2, $3, 'Hours', $4::numeric, '2026-01-01', 'Ok', 0, $4::numeric, '2026-01-01T00:00:00Z', now(), now())
            """, machine.Meter, company.Id, machine.Id, machine.Initial);
    }
}
