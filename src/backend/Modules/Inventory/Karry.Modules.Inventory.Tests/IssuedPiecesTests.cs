using System.Net;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The pieces issued to a work order, as Maintenance offers them for a replacement (ADR-0058 §11).</summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class IssuedPiecesTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    private async Task<IReadOnlyList<IssuedPiece>> OutAsync(Guid company, Guid order)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company));
        return await scope.ServiceProvider.GetRequiredService<IIssuedPieces>().OfWorkOrderAsync(order, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_piece_is_out_until_it_comes_back_and_again_when_it_is_issued_again()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 450, serials = These("sn-1", "SN-2") });
        var issue = await store.IssueAsync(new { itemId = item, quantity = 2, serials = These("SN-1", "SN-2") });
        await store.ReturnAsync(issue.Id, new { line = 0, quantity = 1, serials = These("SN-1") });

        (await OutAsync(store.Company, store.Order)).Should().Equal(new IssuedPiece("INJ", "SN-2"));

        (await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("SN-1") })).Status.Should().Be(HttpStatusCode.Created);

        (await OutAsync(store.Company, store.Order)).Should().Equal(new IssuedPiece("INJ", "SN-2"), new IssuedPiece("INJ", "SN-1"));
    }

    [Fact]
    public async Task Only_the_pieces_of_that_order_in_that_company_are_out()
    {
        var (store, other) = (await StoreDriver.StartAsync(host), await StoreDriver.StartAsync(host));
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("SN-1") });
        await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("SN-1") });

        (await OutAsync(other.Company, store.Order)).Should().BeEmpty();
        (await OutAsync(store.Company, Guid.CreateVersion7())).Should().BeEmpty();
    }
}
