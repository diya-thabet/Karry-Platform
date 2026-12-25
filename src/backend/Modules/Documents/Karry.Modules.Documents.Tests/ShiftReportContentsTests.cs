using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Verification.Contracts;
using static Karry.Modules.Documents.Tests.ReportReaders;
using static Karry.Modules.Documents.Tests.ShiftWorld;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Documents.Tests;

/// <summary>
/// The shift report's content (ADR-0040 §2, §3, US-P2-SIG-05 AC1): a site's entries of a shift read through the owning
/// modules' contracts, only for a reader of that site; masked for the reader (TC-P2-DOC-003); its canonical hash.
/// </summary>
[Trait("Story", "US-P2-SIG-05")]
public sealed class ShiftReportContentsTests
{
    private static readonly DateOnly Day = new(2026, 11, 26);

    private readonly ShiftWorld world = new();

    [Fact]
    public async Task A_shift_report_lists_each_entry_with_machine_operator_values_delta_review_controller_flags_and_signature()
    {
        var (reviewed, open) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        world.Entries.Add(Entry(reviewed, 1250.0m, 1258.5m) with { Flags = ["RULE-FO-02"], EnvelopeId = Guid.Parse("0192f0a1-0000-7000-8000-00000000e001") });
        world.Entries.Add(Entry(open, 1258.5m, null) with { EnvelopeId = Guid.Parse("0192f0a1-0000-7000-8000-00000000e002") });
        world.Outcomes.Add(new ReviewOutcome(reviewed, 1, "approved", "ctl-1", DateTimeOffset.UtcNow, null));
        world.Images[Guid.Parse("0192f0a1-0000-7000-8000-00000000e001")] = "sha256:" + new string('9', 64);

        var report = (await Contents(Reader(Roles.SiteManager, Site.Id)).OfShiftAsync(Site.Id, Day, "M", CancellationToken.None)).Value;
        var content = report.Content;

        (content.Company, content.SiteCode, content.ShiftDate, content.ShiftCode).Should().Be(("Carrière Démo B", "CAR-KAK", Day, "M"));
        content.Columns.Should().Equal("machine", "operator", "start", "end", "delta", "unit", "status", "review", "controller", "flags", "signature");
        string[][] expected =
        [
            ["PEL-01", "Mamadou Diallo", "1250.0", "1258.5", "8.5", "hours", "closed", "approved", "Awa Camara", "RULE-FO-02", "sha256:" + new string('9', 64)],
            ["PEL-01", "Mamadou Diallo", "1258.5", "", "", "hours", "open", "not_reviewed", "", "", ""],
        ];
        content.Rows.Should().BeEquivalentTo(expected, options => options.WithStrictOrdering());
        report.ImageKeys.Should().Equal(new Dictionary<string, string>
        {
            ["sha256:" + new string('9', 64)] = $"tenants/{Company.Value:D}/devices/{Tablet:D}/evidence/{new string('9', 64)}",
        }, "a signature image is read from the evidence of the tablet that signed the entry");
    }

    [Fact]
    public async Task A_reader_of_another_site_gets_the_same_not_found_as_an_unknown_site_and_a_shift_code_is_required()
    {
        var elsewhere = await Contents(Reader(Roles.SiteManager, Guid.CreateVersion7())).OfShiftAsync(Site.Id, Day, "M", CancellationToken.None);
        var unknown = await Contents(Reader(Roles.SiteManager, null)).OfShiftAsync(Guid.CreateVersion7(), Day, "M", CancellationToken.None);
        var noShift = await Contents(Reader(Roles.SiteManager, null)).OfShiftAsync(Site.Id, Day, " ", CancellationToken.None);

        (elsewhere.Error, unknown.Error, noShift.Error).Should().Be((ShiftReportContents.NotFound, ShiftReportContents.NotFound, ShiftReportContents.ShiftInvalid));
    }

    [Fact]
    public async Task A_shift_beyond_the_limit_is_refused_rather_than_printed_short()
    {
        for (var i = 0; i <= IShiftEntriesOfShift.MaxEntries; i++)
        {
            world.Entries.Add(Entry(Guid.CreateVersion7(), i, i + 1));
        }

        (await Contents(Reader(Roles.TenantAdmin, null)).OfShiftAsync(Site.Id, Day, "M", CancellationToken.None)).Error.Should().Be(ShiftReportContents.TooLong);
    }

    [Fact]
    [Trait("TestCase", "TC-P2-DOC-003")]
    public void A_column_the_readers_role_may_not_see_is_absent_from_their_report_and_present_for_a_role_that_may()
    {
        var rows = new[] { new ShiftReportRow(Guid.CreateVersion7(), Site.Id, "PEL-01", "Mamadou Diallo", "1.0", "2.0", "1.0", "hours", "closed", "approved", "Awa", "", "") };
        var columns = (IReadOnlyList<ExportColumn<ShiftReportRow>>)[.. ShiftReportColumns.All, new("fuel_cost", _ => "1 250 GNF", ReportReaders.FuelCost)];

        var heading = new ShiftReportHeading("C", Site, Day, "M");

        var field = ShiftReportContents.Compose(Reader(Roles.Operator, Site.Id).Current, columns, rows, heading);
        var manager = ShiftReportContents.Compose(Reader(Roles.SiteManager, Site.Id).Current, columns, rows, heading);

        field.Columns.Should().NotContain("fuel_cost", "a masked column is absent, not blanked");
        field.Rows[0].Should().NotContain("1 250 GNF");
        manager.Columns.Should().Contain("fuel_cost");
        manager.Rows[0].Should().Contain("1 250 GNF");
        field.Hash().Should().NotBe(manager.Hash(), "each reader's document is bound to what it shows");
    }

    [Fact]
    public void The_content_hash_is_the_sha256_of_its_canonical_form_and_any_change_changes_it()
    {
        var content = Small();
        var same = Small();
        var changed = content with { Rows = [["PEL-01", "1.1"]] };

        content.Hash().Should().MatchRegex("^sha256:[0-9a-f]{64}$").And.Be(same.Hash());
        changed.Hash().Should().NotBe(content.Hash());
        System.Text.Encoding.UTF8.GetString(content.Canonical()).Should().StartWith("{\"columns\":[\"machine\",\"start\"],\"company\":\"C\"", "RFC 8785 sorts the keys");
    }

    private static ShiftReportContent Small() => new()
    {
        Company = "C",
        SiteCode = "S",
        SiteName = "Site",
        ShiftDate = Day,
        ShiftCode = "M",
        Columns = ["machine", "start"],
        Rows = [["PEL-01", "1.0"]],
    };

    /// <summary>An entry of the excavator, signed on the tablet; still open without an end value.</summary>
    private static ShiftReportEntry Entry(Guid root, decimal start, decimal? end) =>
        new()
        {
            RootId = root,
            Version = 1,
            AssetId = Excavator,
            OperatorId = Operator,
            MeterKind = "hours",
            StartedAt = DateTimeOffset.UtcNow.AddHours(-8),
            StartValue = start,
            EndedAt = end is null ? null : DateTimeOffset.UtcNow,
            EndValue = end,
            Status = end is null ? "open" : "closed",
            Flags = [],
            EnvelopeId = Guid.CreateVersion7(),
            DeviceId = Tablet,
        };

    private ShiftReportContents Contents(ICallerAccess reader)
    {
        var tenant = new TenantContext();
        tenant.Set(Company);
        return new ShiftReportContents(reader, tenant, world, world, world, world, world, world, world);
    }
}
