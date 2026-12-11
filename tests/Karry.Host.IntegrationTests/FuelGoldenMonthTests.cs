using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The generator's fuel month (P3.0, <c>tests/vectors/fuel-golden-month.json</c>) sent through the real upload, in the
/// order it happened (P3.10's "done when"). The books of every storage and day must be the oracle's to 0.01 L, and the
/// flags exactly the seeded ones, with RULE-FUEL-05 on the refuels the oracle calls anomalies. The month is moved to end yesterday.
/// </summary>
[Trait("Story", "US-P3-FUEL-04")]
public sealed class FuelGoldenMonthTests(SyncHost host) : IClassFixture<SyncHost>
{
    private sealed record Month
    {
        public required JsonElement Data { get; init; }

        public required Company Company { get; init; }

        public required string Admin { get; init; }

        public required TestTablet Tablet { get; init; }

        /// <summary>Days to add to a date of the vector.</summary>
        public required int Shift { get; init; }

        /// <summary>The server's ID of each storage of the vector.</summary>
        public Dictionary<string, Guid> Storages { get; } = new(StringComparer.Ordinal);

        /// <summary>The server's machine and hour meter of each machine of the vector.</summary>
        public Dictionary<string, (Guid Asset, Guid Meter)> Machines { get; } = new(StringComparer.Ordinal);

        public JsonElement.ArrayEnumerator All(string list) => Data.GetProperty(list).EnumerateArray();

        public JsonElement.ArrayEnumerator Golden(string list) => Data.GetProperty("golden").GetProperty(list).EnumerateArray();

        public DateTimeOffset At(JsonElement item) => item.GetProperty("at").GetDateTimeOffset().AddDays(Shift);

        public string Day(string day) => DateOnly.Parse(day, CultureInfo.InvariantCulture).AddDays(Shift).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static string Text(JsonElement item, string name) => item.GetProperty(name).GetString()!;

    private static decimal Number(JsonElement item, string name) => decimal.Parse(Text(item, name), CultureInfo.InvariantCulture);

    private static int Millimetres(JsonElement item, string name) => (int)(Number(item, name) * 10m);

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-008")]
    public async Task The_generated_fuel_month_gives_the_oracles_books_and_exactly_the_seeded_flags()
    {
        var month = await MonthAsync();
        await RegisterStoragesAsync(month);
        await RegisterMachinesAsync(month);

        await SendAsync(month);

        await BooksAreTheOraclesAsync(month);
        await FlagsAreTheSeededOnesAsync(month);
        await MachinesShowTheOraclesConsumptionAsync(month);
        await TotalsAddUpToTheMonthsRefuelsAsync(month);
        await TheDashboardCountsWhatTheTablesHoldAsync(month);
        await TheMonthlyReportIsMadeFromTheseRecordsAsync(month);
        await AFailedMeterMakesItsIntervalsEstimatesAsync(month);
    }

    /// <summary>
    /// The report of the month the server received those records in (US-P3-INT-02, P3.13's demo step 5): made by the
    /// run through every module's own figures, kept in the archive and downloadable.
    /// </summary>
    private async Task TheMonthlyReportIsMadeFromTheseRecordsAsync(Month month)
    {
        var today = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime);
        var received = new DateOnly(today.Year, today.Month, 1);
        var morningAfter = new DateTimeOffset(received.AddMonths(1).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);

        var run = await host.Services.GetRequiredService<IssueDueReports>().RunAtAsync(morningAfter, Ct);

        run.Failed.Should().Be(0);
        var listed = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/documents/monthly-reports", month.Admin), HttpStatusCode.OK);
        var report = listed.EnumerateArray().Single();
        report.GetProperty("month").GetDateTime().Should().Be(received.ToDateTime(TimeOnly.MinValue));
        using var pdf = await host.SendAsync(HttpMethod.Get, $"/api/v1/documents/monthly-reports/{report.GetProperty("id").GetGuid()}", month.Admin);
        (await pdf.Content.ReadAsByteArrayAsync(Ct)).Should().StartWith("%PDF"u8.ToArray());
        var figures = await FiguresAsync(month.Company, received);
        figures["integrity.flags_opened"].Should().NotBe("0");
        figures["trust.signed_records"].Should().NotBe("0");
        figures.Keys.Should().Contain(["fuel.machines_without_baseline", "weighbridge.ticket_reversals", "verification.entries_waiting"]);
    }

    private async Task<Dictionary<string, string>> FiguresAsync(Company company, DateOnly month)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company.Id));
        var content = await scope.ServiceProvider.GetRequiredService<MonthlyReportContents>().OfAsync(month, Ct);
        return content.Lines.Where(l => l.Subject is null).ToDictionary(l => l.Code, l => l.Value, StringComparer.Ordinal);
    }

    private async Task<Month> MonthAsync()
    {
        var path = Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-golden-month.json");
        var data = JsonDocument.Parse(await File.ReadAllTextAsync(path, Ct)).RootElement.Clone();
        var company = await host.CompanyAsync("fuel-month");
        var tablet = await host.TabletAsync(company);
        var start = DateOnly.Parse(Text(data, "start"), CultureInfo.InvariantCulture);
        var first = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime).AddDays(-data.GetProperty("days").GetInt32() - 1);
        return new Month { Data = data, Company = company, Admin = host.Admin(company), Tablet = tablet, Shift = first.DayNumber - start.DayNumber };
    }

    /// <summary>Each storage with its calibration table and the opening stock, dipped the day before the month.</summary>
    private async Task RegisterStoragesAsync(Month month)
    {
        var before = month.Day(DateOnly.Parse(Text(month.Data, "start"), CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        foreach (var (storage, index) in month.All("storages").Select((s, i) => (s, i)))
        {
            var tank = Text(storage, "kind") == "fixed_tank";
            var created = await ReadAsync(await host.SendAsync(HttpMethod.Post, "/api/v1/fuel/storages", month.Admin, new
            {
                siteId = month.Company.North,
                code = tank ? $"T-{index + 1:00}" : $"B-{index + 1:00}",
                kind = tank ? "tank" : "bowser",
                product = "diesel",
                name = tank ? "Cuve" : "Citerne",
                capacityLitres = Number(storage, "capacity_litres"),
            }), HttpStatusCode.Created);
            var id = created.GetProperty("id").GetGuid();
            month.Storages[Text(storage, "id")] = id;
            var csv = string.Join('\n', storage.GetProperty("calibration").EnumerateArray().Select(p => $"{p[0].GetString()};{p[1].GetString()}"));
            await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/fuel/storages/{id}/calibrations", month.Admin, new { effectiveFrom = "2026-01-02", csv }), HttpStatusCode.Created);
            await ReadAsync(
                await host.SendAsync(HttpMethod.Post, $"/api/v1/fuel/storages/{id}/opening-stock", month.Admin, new { dipCm = Number(storage, "opening_dip_cm"), on = before }),
                HttpStatusCode.Created);
        }
    }

    /// <summary>The generator's machines on the site, each with its tank and an hour meter.</summary>
    private async Task RegisterMachinesAsync(Month month)
    {
        foreach (var machine in month.All("assets"))
        {
            var (asset, meter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            await host.ExecuteAsync(
                """
                WITH asset AS (
                  INSERT INTO assets.assets (id, tenant_id, code, name, type, make, model, site_id, status, label_token, fuel_tank_litres, created_at, changed_at)
                  VALUES ($1, $2, $3, $3, $7, 'Caterpillar', '336', $4, 'Active', $5, $6, now(), now())
                  RETURNING id, tenant_id, site_id)
                INSERT INTO assets.site_assignments (tenant_id, asset_id, site_id, "from") SELECT tenant_id, id, site_id, '2026-01-01' FROM asset
                """, asset, month.Company.Id, Text(machine, "code"), month.Company.North, $"GOLD{asset:N}"[^26..].ToUpperInvariant(), Number(machine, "tank_capacity_litres"), Text(machine, "type"));
            await host.ExecuteAsync(
                """
                INSERT INTO assets.meters (id, tenant_id, asset_id, kind, initial_reading, installed_on, status, "offset", last_value, last_read_at, created_at, changed_at)
                VALUES ($1, $2, $3, 'Hours', 0, '2026-01-01', 'Ok', 0, 0, '2026-01-01T00:00:00Z', now(), now())
                """, meter, month.Company.Id, asset);
            month.Machines[Text(machine, "id")] = (asset, meter);
        }
    }

    /// <summary>Every dip, delivery and refuel as the tablet signs it, in time order, in batches the server takes.</summary>
    private static async Task SendAsync(Month month)
    {
        var records = month.All("deliveries").Select(d => (At: month.At(d), Type: "fuel.delivery", Payload: DeliveryPayload(month, d)))
            .Concat(month.All("dispenses").Select(d => (At: month.At(d), Type: "fuel.dispense", Payload: DispensePayload(month, d))))
            .Concat(month.All("dips").Select(d => (At: month.At(d), Type: "fuel.dip", Payload: DipPayload(month, d))))
            .OrderBy(r => r.At);
        var commands = records.Select((r, i) => Command(month.Tablet, i + 1, r.Type + ".record.v1", r.Payload));
        foreach (var batch in commands.Chunk(50))
        {
            var response = await month.Tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands = batch });
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString())
                .Should().OnlyContain(s => s == "accepted" || s == "conflict", body.ToString());
        }
    }

    private static JsonObject DipPayload(Month month, JsonElement dip)
    {
        var record = Dip(month.Storages[Text(dip, "storage_id")], month.At(dip));
        record["dipId"] = Text(dip, "id");
        record["dipMm"] = Millimetres(dip, "dip_cm");
        return Signed(month.Tablet, "fuel.dip", "dipId", record, month.Company.Operator);
    }

    private static JsonObject DeliveryPayload(Month month, JsonElement delivery)
    {
        var record = Delivery(month.Storages[Text(delivery, "storage_id")], month.At(delivery));
        record["deliveryId"] = Text(delivery, "id");
        record["noteNumber"] = Text(delivery, "delivery_note");
        record["orderedLitres"] = Number(delivery, "ordered_litres");
        record["deliveredLitres"] = Number(delivery, "delivered_litres");
        record["dipBeforeMm"] = Millimetres(delivery, "dip_before_cm");
        record["dipAfterMm"] = Millimetres(delivery, "dip_after_cm");
        return Signed(month.Tablet, "fuel.delivery", "deliveryId", record, month.Company.Operator);
    }

    private static JsonObject DispensePayload(Month month, JsonElement dispense)
    {
        var (asset, meter) = month.Machines[Text(dispense, "asset_id")];
        var litres = Number(dispense, "litres");
        var record = Dispense(month.Storages[Text(dispense, "storage_id")], asset, month.At(dispense));
        record["dispenseId"] = Text(dispense, "id");
        record["litres"] = litres;
        record["totalizerBefore"] = 5000;
        record["totalizerAfter"] = 5000 + litres;
        record["meterId"] = meter.ToString();
        record["meterReading"] = Number(dispense, "meter");
        return CoSigned(month.Tablet, record, month.Company.Operator, month.Company.Roaming);
    }

    /// <summary>Every day of every storage: what the server adds up is what the oracle added up.</summary>
    private async Task BooksAreTheOraclesAsync(Month month)
    {
        var (served, expected) = (new List<string>(), new List<string>());
        foreach (var line in month.Golden("days"))
        {
            var (storage, day) = (month.Storages[Text(line, "storage_id")], month.Day(Text(line, "day")));
            var report = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/storages/{storage}/reconciliation?from={day}", month.Admin), HttpStatusCode.OK);
            var moved = report.GetProperty("movements");
            var result = report.GetProperty("result");
            expected.Add(Books(
                (storage, day),
                [Number(line, "opening"), Number(line, "delivered"), Number(line, "dispensed"), Number(line, "closing"), Number(line, "variance")],
                line.GetProperty("flag").GetBoolean()));
            served.Add(Books(
                (storage, day),
                [
                    report.GetProperty("opening").GetProperty("litres").GetDecimal(), moved.GetProperty("delivered").GetDecimal(),
                    moved.GetProperty("refuelled").GetDecimal(), report.GetProperty("closing").GetProperty("litres").GetDecimal(), result.GetProperty("variance").GetDecimal(),
                ],
                result.GetProperty("exceeds").GetBoolean()));
        }

        served.Should().Equal(expected);
    }

    private static string Books((Guid Storage, string Day) of, decimal[] litres, bool flagged) =>
        $"{of.Storage} {of.Day} {string.Join(' ', litres.Select(l => l.ToString("0.00", CultureInfo.InvariantCulture)))} {flagged}";

    /// <summary>Each machine's consumption as the portal reads it: the oracle's rates and anomalies (TC-P3-FUEL-005).</summary>
    private async Task MachinesShowTheOraclesConsumptionAsync(Month month)
    {
        var served = new List<string>();
        foreach (var (asset, _) in month.Machines.Values)
        {
            var report = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/machines/{asset}/consumption", month.Admin), HttpStatusCode.OK);
            served.AddRange(report.GetProperty("intervals").EnumerateArray().Select(i => Interval(i.GetProperty("dispenseId"), i)));
        }

        var expected = month.Golden("intervals").Select(i => Interval(i.GetProperty("dispense_id"), i)).ToList();
        served.Should().BeEquivalentTo(expected);
        await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/machines/{Guid.CreateVersion7()}/consumption", month.Admin), HttpStatusCode.NotFound);
    }

    /// <summary>An interval as one line; the server writes a rate as a number, the vector as text.</summary>
    private static string Interval(JsonElement dispense, JsonElement interval)
    {
        var rate = interval.GetProperty("rate");
        var written = rate.ValueKind == JsonValueKind.Null ? "-" : decimal.Parse(rate.ToString(), CultureInfo.InvariantCulture).ToString("0.000", CultureInfo.InvariantCulture);
        return $"{dispense.GetString()} {written} {interval.GetProperty("anomaly").GetBoolean()}";
    }

    /// <summary>A meter recorded as failed mid-month marks the intervals from then on, and only that machine's (TC-P3-FUEL-007).</summary>
    private async Task AFailedMeterMakesItsIntervalsEstimatesAsync(Month month)
    {
        var (asset, meter) = month.Machines.Values.First();
        var failed = DateTimeOffset.UtcNow.AddDays(-10);
        await host.ExecuteAsync(
            """
            INSERT INTO assets.meter_events (id, tenant_id, meter_id, asset_id, kind, occurred_at, reason, photos, recorded_by, recorded_at)
            VALUES (gen_random_uuid(), $1, $2, $3, 'Failed', $4, 'The meter stopped', '{}', 'admin', now())
            """, month.Company.Id, meter, asset, failed);

        var report = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/machines/{asset}/consumption", month.Admin), HttpStatusCode.OK);

        report.GetProperty("intervals").EnumerateArray().Should().OnlyContain(
            i => i.GetProperty("estimated").GetBoolean() == (i.GetProperty("at").GetDateTimeOffset() >= failed));
        report.GetProperty("intervals").EnumerateArray().Should().Contain(i => i.GetProperty("estimated").GetBoolean());
        report.GetProperty("intervals").EnumerateArray().Select(i => i.GetProperty("at").GetDateTimeOffset()).Should().BeInDescendingOrder("the newest interval comes first");
        report.GetProperty("intervals").EnumerateArray().Should().OnlyContain(i => i.GetProperty("storageId").GetGuid() != Guid.Empty && i.GetProperty("previousStorageId").GetGuid() != Guid.Empty);
    }

    /// <summary>The totals by site and by machine both add up to the litres of the month's refuels (US-P3-FUEL-06 AC2).</summary>
    private async Task TotalsAddUpToTheMonthsRefuelsAsync(Month month)
    {
        var (first, last) = (month.Day(Text(month.Data, "start")), DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var expected = month.All("dispenses").Sum(d => Number(d, "litres"));
        foreach (var group in new[] { "site", "asset" })
        {
            var report = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/consumption?from={first}&to={last}&by=month&group={group}", month.Admin), HttpStatusCode.OK);
            var totals = report.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("total")).ToList();
            totals.Sum(t => t.GetProperty("litres").GetDecimal()).Should().Be(expected, group);
            totals.Sum(t => t.GetProperty("refuels").GetInt32()).Should().Be(month.All("dispenses").Count(), group);
        }

        await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/consumption?from={first}&to={last}&group=driver", month.Admin), HttpStatusCode.BadRequest);
    }

    /// <summary>Every module's tile is on the dashboard, and the open fuel flags equal those the month raised (TC-P3-INT-003).</summary>
    private async Task TheDashboardCountsWhatTheTablesHoldAsync(Month month)
    {
        var report = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/integrity/dashboard", month.Admin), HttpStatusCode.OK);

        var ranked = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/integrity/leaderboard", month.Admin), HttpStatusCode.OK);
        ranked.GetProperty("boards").EnumerateArray().Select(b => b.GetProperty("board").GetString()).Should().Equal("controllers", "sites", "weighmasters");
        report.GetProperty("counts").EnumerateArray().Select(c => c.GetProperty("tile").GetString()).Should().Equal("overdue_reviews", "reversals", "unsynced_devices");
        var anomalies = report.GetProperty("open").EnumerateArray().Single(t => t.GetProperty("rule").GetString() == "RULE-FUEL-05");
        var listed = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/integrity/flags?rule=RULE-FUEL-05&limit=200", month.Admin), HttpStatusCode.OK);
        anomalies.GetProperty("count").GetInt32().Should().Be(listed.GetProperty("items").GetArrayLength());
    }

    /// <summary>The seeded anomalies, flag for flag: the tank days and the delivery are the oracle's, the refuels the seeds'.</summary>
    private async Task FlagsAreTheSeededOnesAsync(Month month)
    {
        var days = month.Golden("days").Where(d => d.GetProperty("flag").GetBoolean())
            .Select(d => $"RULE-FUEL-04 {month.Storages[Text(d, "storage_id")]} {month.Day(Text(d, "day"))}").ToList();
        var deliveries = month.Golden("deliveries").Where(d => d.GetProperty("flag").GetBoolean()).Select(d => $"RULE-FUEL-01 {Text(d, "delivery_id")}").ToList();
        (days.Count, deliveries.Count).Should().Be((2, 1), "the seeded 150 L, the short delivery and its day: an empty vector would pass for nothing");

        var small = Refuels(month, "frequent_small_refuels");
        // The three small refuels come 0.3 h apart, under the 0.5 h a refuel expects, so RULE-FUEL-06 speaks of them too.
        var refuels = Refuels(month, "over_capacity").Select(id => $"RULE-FUEL-02 {id}")
            .Concat(Refuels(month, "refuel_without_usage").Concat(small).Select(id => $"RULE-FUEL-06 {id}"))
            .Append($"RULE-FUEL-08 {small[^1]}");

        var burnt = month.Golden("intervals").Where(i => i.GetProperty("anomaly").GetBoolean()).Select(i => $"RULE-FUEL-05 {Text(i, "dispense_id")}").ToList();
        burnt.Should().NotBeEmpty("a machine burns 25 % more from the middle of the month");

        (await FlagsAsync(month)).Should().BeEquivalentTo(days.Concat(deliveries).Concat(refuels).Concat(burnt));
    }

    /// <summary>The refuels a seeded anomaly of this kind lists, in time order.</summary>
    private static List<string> Refuels(Month month, string kind) =>
        [.. month.All("seeded").Single(s => Text(s, "kind") == kind).GetProperty("dispense_ids").EnumerateArray().Select(id => id.GetString()!)];

    /// <summary>The open fuel flags, each as its rule and what it is about.</summary>
    private async Task<List<string>> FlagsAsync(Month month)
    {
        var page = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/integrity/flags?status=open&limit=100", month.Admin), HttpStatusCode.OK);
        page.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null, "one page holds the month's flags");
        return [.. page.GetProperty("items").EnumerateArray().Select(flag => Text(flag, "rule") == "RULE-FUEL-04"
            ? $"{Text(flag, "rule")} {Text(flag.GetProperty("details"), "storageId")} {Text(flag.GetProperty("details"), "day")}"
            : $"{Text(flag, "rule")} {flag.GetProperty("subject").GetProperty("id").GetString()}")];
    }
}
