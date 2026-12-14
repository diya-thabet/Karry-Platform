using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The Excel import of parts (US-P4-MNT-01, ADR-0027): a row per part, known by its name.</summary>
[Trait("Story", "US-P4-MNT-01")]
public sealed class ComponentImportTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImportRow Row(int number, params (string Column, string Text)[] cells) =>
        new(number, cells.ToDictionary(c => c.Column, c => new ImportCell($"{c.Column}{number}", c.Text), StringComparer.Ordinal));

    private static ImportRow Teeth(int number = 2, params (string Column, string Text)[] more) =>
        Row(number, [("name", "Dents de godet"), ("category", "wear-part"), ("assetTypes", "excavator; wheel-loader"), ("criticality", "a"), .. more]);

    [Fact]
    public async Task A_sheet_adds_a_part_and_a_later_one_changes_only_what_its_cells_say()
    {
        var tenant = Guid.CreateVersion7();

        var added = await CommitAsync(tenant, Teeth(2, ("hours", "450,5"), ("supplier", "Esco"), ("partNumbers", "V39SD; V39TL"), ("abrasionSensitive", "oui")));
        added.Created.Should().Be(1);

        var changed = await CommitAsync(tenant, Teeth(2, ("tonnes", "80000"), ("leadTimeDays", "21")));
        changed.Updated.Should().Be(1);

        var sheet = (await SheetsAsync(tenant)).Should().ContainSingle().Which;
        sheet.AssetTypes.Should().Equal("excavator", "wheel-loader");
        sheet.Lives.Should().Equal(new RatedLife("hours", 450.5m), new RatedLife("tonnes", 80_000m));
        sheet.PartNumbers.Select(p => p.Number).Should().Equal("V39SD", "V39TL");
        (sheet.Supplier, sheet.LeadTimeDays, sheet.AbrasionSensitive).Should().Be(("Esco", 21, true));

        (await CommitAsync(tenant, Teeth())).Unchanged.Should().Be(1);
    }

    [Fact]
    public async Task A_wrong_cell_is_named_and_nothing_is_written()
    {
        var tenant = Guid.CreateVersion7();

        var commit = await CommitAsync(tenant,
            Teeth(2, ("hours", "450")),
            Row(3, ("name", "Sans durée"), ("category", "filter"), ("assetTypes", "excavator"), ("criticality", "B")),
            Row(4, ("name", "Faux"), ("category", "gadget"), ("assetTypes", "excavator"), ("criticality", "B"), ("hours", "1")),
            Row(5, ("name", "Faux aussi"), ("category", "filter"), ("assetTypes", "excavator"), ("criticality", "B"), ("hours", "1"), ("abrasionSensitive", "peut-être")));

        commit.Committed.Should().BeFalse();
        commit.Validation.Issues.Select(i => (i.Row, i.Column, i.Code)).Should().BeEquivalentTo(new[]
        {
            (3, "hours", "maintenance.lives_invalid"), (4, "category", "maintenance.category_invalid"), (5, "abrasionSensitive", "maintenance.yes_no_invalid"),
        });
        (await SheetsAsync(tenant)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_plan_without_maintenance_imports_nothing()
    {
        var tenant = Guid.CreateVersion7();
        host.WithoutMaintenance.Add(tenant);

        var commit = await CommitAsync(tenant, Teeth(2, ("hours", "450")));

        commit.Validation.Issues.Should().ContainSingle().Which.Code.Should().Be("billing.feature_not_in_plan");
        commit.Created.Should().Be(0);
    }

    private async Task<T> InCompanyAsync<T>(Guid tenant, Func<IServiceProvider, Task<T>> act)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return await act(scope.ServiceProvider);
    }

    private Task<ImportCommit> CommitAsync(Guid tenant, params ImportRow[] rows) =>
        InCompanyAsync(tenant, services => ActivatorUtilities.CreateInstance<ComponentImport>(services).CommitAsync(rows, Ct));

    private Task<IReadOnlyList<ComponentSheet>> SheetsAsync(Guid tenant) =>
        InCompanyAsync<IReadOnlyList<ComponentSheet>>(tenant, async services =>
            [.. (await services.GetRequiredService<ComponentCatalog>().ListAsync(includeArchived: true, Ct)).Select(p => p.Sheet)]);
}
