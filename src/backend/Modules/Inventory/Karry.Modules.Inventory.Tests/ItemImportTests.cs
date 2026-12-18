using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The items sheet (US-P5-INV-02 AC2): a row read over what the item already says, kept in the database.</summary>
[Trait("Story", "US-P5-INV-02")]
public sealed class ItemImportTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static ImportRow Row(params (string Column, string Text)[] cells) =>
        new(2, cells.ToDictionary(cell => cell.Column, cell => new ImportCell("A2", cell.Text), StringComparer.Ordinal));

    private static ItemSheet Kept => ItemSheet.Of(new ItemInput
    {
        Code = "FIL-01",
        Name = "Filtre",
        Category = "filter",
        Unit = "pcs",
        Tracking = "lot",
        Criticality = "A",
        PartNumbers = [new("1R-0750", true)],
        Packs = [new("Carton", 12m)],
    }).Value;

    private static (ItemSheet Sheet, IReadOnlyList<ImportIssue> Issues) Read(ImportRow row, ItemSheet? kept)
    {
        var reader = new RowReader(row);
        var sheet = ItemSheet.Of(ItemRow.Read(reader, kept));
        return (sheet.Value, reader.Issues);
    }

    private static readonly (string, string)[] Required = [("code", "fil-01"), ("name", "Filtre"), ("category", "Filter"), ("unit", "PCS")];

    [Fact]
    public void Empty_optional_cells_keep_what_the_item_has()
    {
        var (sheet, issues) = Read(Row(Required), Kept);

        issues.Should().BeEmpty();
        sheet.SaysTheSameAs(Kept).Should().BeTrue();
    }

    [Fact]
    public void A_pack_and_numbers_are_added_to_what_is_known()
    {
        var (sheet, _) = Read(Row([.. Required, ("packName", "Palette"), ("packQuantity", "480"), ("partNumbers", "1r-0750; AB-2")]), Kept);

        sheet.Packs.Should().Equal(new ItemPack("Carton", 12m), new ItemPack("Palette", 480m));
        sheet.PartNumbers.Should().Equal(new ItemPartNumber("1r-0750", true), new ItemPartNumber("AB-2", false));
    }

    [Theory]
    [InlineData("packName", "Carton", "packQuantity")]
    [InlineData("packQuantity", "6", "packName")]
    public void A_pack_needs_its_name_and_its_quantity(string given, string text, string missing)
    {
        var reader = new RowReader(Row([.. Required, (given, text)]));

        ItemRow.Read(reader, kept: null);

        reader.Issues.Should().ContainSingle().Which.Column.Should().Be(missing);
    }

    [Fact]
    public async Task A_sheet_adds_items_a_later_one_changes_them_and_a_wrong_row_writes_nothing()
    {
        var tenant = Guid.CreateVersion7();

        var added = await CommitAsync(tenant, Row(Required));
        var changed = await CommitAsync(tenant, Row([.. Required, ("criticality", "a")]));
        var again = await CommitAsync(tenant, Row([.. Required, ("criticality", "a")]));
        var wrong = await CommitAsync(tenant, Row(("code", "NEW"), ("name", "Neuf"), ("category", "gadget"), ("unit", "pcs")));

        (added.Created, changed.Updated, again.Unchanged).Should().Be((1, 1, 1));
        wrong.Validation.Issues.Should().ContainSingle().Which.Column.Should().Be("category");
        (await ItemsAsync(tenant)).Should().ContainSingle().Which.Criticality.Should().Be("A");
    }

    [Fact]
    public async Task An_import_cannot_change_the_unit_of_an_item_that_has_had_stock()
    {
        var tenant = Guid.CreateVersion7();
        await CommitAsync(tenant, Row(Required));
        await InCompanyAsync(tenant, async services =>
        {
            var store = services.GetRequiredService<IStockItemStore>();
            var item = (await store.FindByCodesAsync(["FIL-01"], TestContext.Current.CancellationToken))[0];
            item.MarkStocked(TimeProvider.System);
            return await store.TrySaveAsync(item, TestContext.Current.CancellationToken);
        });

        var changed = await CommitAsync(tenant, Row(("code", "FIL-01"), ("name", "Filtre"), ("category", "filter"), ("unit", "l")));

        changed.Validation.Issues.Should().ContainSingle().Which.Code.Should().Be("inventory.item_stocked");
    }

    private async Task<T> InCompanyAsync<T>(Guid tenant, Func<IServiceProvider, Task<T>> act)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return await act(scope.ServiceProvider);
    }

    private Task<ImportCommit> CommitAsync(Guid tenant, ImportRow row) =>
        InCompanyAsync(tenant, services => ActivatorUtilities.CreateInstance<ItemImport>(services).CommitAsync([row], TestContext.Current.CancellationToken));

    private Task<IReadOnlyList<ItemSheet>> ItemsAsync(Guid tenant) =>
        InCompanyAsync<IReadOnlyList<ItemSheet>>(tenant, async services =>
            [.. (await services.GetRequiredService<ItemCatalog>().ListAsync(includeArchived: true, TestContext.Current.CancellationToken)).Select(i => i.Sheet)]);
}
