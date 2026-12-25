using System.Net;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>What keeps the currency of a site or company from changing, and what a store does once it has changed (C-46, ADR-0060 §14).</summary>
[Trait("Story", "US-P5-INV-09")]
public sealed class StockCurrencyTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Own = "XOF";

    private const string Other = "MAD";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<StoreDriver> StoreAsync(string? currency = Own)
    {
        var store = await StoreDriver.StartAsync(host);
        if (currency is not null)
        {
            host.Sites.Currencies[store.Site] = currency;
        }

        return store;
    }

    private async Task<T> AsCompanyAsync<T>(StoreDriver store, Func<IServiceProvider, Task<T>> ask)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(store.Company));
        return await ask(scope.ServiceProvider);
    }

    private Task<bool> SiteIsHeldAsync(StoreDriver store, string becomes) =>
        AsCompanyAsync(store, services => services.GetRequiredService<ISiteCurrencyUse>().IsValuedInAnotherAsync(store.Site, becomes, Ct));

    private Task<bool> CompanyIsHeldAsync(StoreDriver store, string becomes) =>
        AsCompanyAsync(store, services => services.GetRequiredService<ICompanyCurrencyUse>().IsValuedInAnotherAsync(becomes, Ct));

    private Task<string> CompanyCurrencyAsync(StoreDriver store) =>
        AsCompanyAsync(store, async services => (await services.GetRequiredService<ITenantDirectory>().FindAsync(new TenantId(store.Company), Ct))!.Currency);

    [Fact]
    public async Task Stock_worth_money_holds_the_currency_of_its_site_until_it_is_gone()
    {
        var store = await StoreAsync();
        var item = await store.ItemAsync("FILTRE");
        (await SiteIsHeldAsync(store, Other)).Should().BeFalse("nothing came in yet");

        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });

        (await SiteIsHeldAsync(store, Other)).Should().BeTrue();
        (await SiteIsHeldAsync(store, Own)).Should().BeFalse("it is valued in that one already");
        (await CompanyIsHeldAsync(store, Other)).Should().BeFalse("the site has its own currency");
        (await SiteIsHeldAsync(await StoreAsync(), Other)).Should().BeFalse("another company's stock does not count");

        (await store.IssueAsync(new { itemId = item, quantity = 2 })).Status.Should().Be(HttpStatusCode.Created);
        (await SiteIsHeldAsync(store, Other)).Should().BeFalse("the store is empty");
    }

    [Fact]
    public async Task Stock_of_a_site_without_its_own_currency_holds_the_companys_even_in_an_archived_store()
    {
        var store = await StoreAsync(currency: null);
        var present = await CompanyCurrencyAsync(store);
        await store.ReceiveAsync(new { itemId = await store.ItemAsync("FILTRE"), quantity = 1, unitPrice = 5 });
        (await store.PostAsync(new($"warehouses/{store.Store}/archive"), new { })).Status.Should().Be(HttpStatusCode.OK);

        (await CompanyIsHeldAsync(store, Other)).Should().BeTrue();
        (await CompanyIsHeldAsync(store, present)).Should().BeFalse();
        (await SiteIsHeldAsync(store, Other)).Should().BeTrue("a currency of its own would be another one than the company's");
    }

    [Fact]
    public async Task Goods_on_the_road_hold_the_currency_of_both_sites_until_they_are_settled()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FILTRE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        (await HeldAsync(road)).Should().Be((true, true, true), "the sender's store is empty, and what left it may come back");

        await road.ReceiveAsync(transfer, new { line = 0, missing = 2 });
        (await HeldAsync(road)).Should().Be((true, true, true), "what is missing still has its value");

        await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 1, reason = "Second camion" });
        await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "written-off", quantity = 1, reason = "Perdu" });
        (await HeldAsync(road)).Should().Be((false, true, true), "only the receiving store holds something now");
    }

    private async Task<(bool Sender, bool Receiver, bool Company)> HeldAsync(TransferDriver road)
    {
        var receiver = await AsCompanyAsync(road.Sender, services => services.GetRequiredService<ISiteCurrencyUse>().IsValuedInAnotherAsync(road.OtherSite, Other, Ct));
        return (await SiteIsHeldAsync(road.Sender, Other), receiver, await CompanyIsHeldAsync(road.Sender, Other));
    }

    [Fact]
    public async Task An_emptied_store_takes_the_new_currency_with_its_next_goods()
    {
        var store = await StoreAsync();
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        await store.IssueAsync(new { itemId = item, quantity = 2 });
        host.Sites.Currencies[store.Site] = Other;

        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 7 });

        var held = await store.HeldAsync(item);
        (held.GetProperty("currency").GetString(), held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((Other, 3m, 21m));
        (await store.IssueAsync(new { itemId = item, quantity = 1 })).Body.GetProperty("total").GetDecimal().Should().Be(7m);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Stock_worth_nothing_does_not_hold_the_currency_and_can_still_be_taken_out()
    {
        var store = await StoreAsync();
        var item = await store.ItemAsync("CAILLOU");
        await store.ReceiveAsync(new { itemId = item, quantity = 4, unitPrice = 0 });
        (await SiteIsHeldAsync(store, Other)).Should().BeFalse();
        host.Sites.Currencies[store.Site] = Other;

        (await store.IssueAsync(new { itemId = item, quantity = 1 })).Status.Should().Be(HttpStatusCode.Created);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 8 });

        var held = await store.HeldAsync(item);
        (held.GetProperty("currency").GetString(), held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((Other, 4m, 8m));
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Parts_issued_in_the_old_currency_do_not_bring_it_back()
    {
        var store = await StoreAsync();
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 5 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 1 })).Id;
        host.Sites.Currencies[store.Site] = Other;

        (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Code.Should().Be("inventory.stock_currency_changed");

        host.Sites.Currencies[store.Site] = Own;
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Status.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_opening_balance_that_waits_does_not_hold_the_currency_and_is_not_posted_in_the_old_one()
    {
        var store = await StoreAsync();
        var item = await store.ItemAsync("FILTRE");
        var opening = await store.PostAsync(new($"warehouses/{store.Store}/openings"), new { lines = new[] { new { itemId = item, quantity = 2, unitPrice = 5 } } });
        (await SiteIsHeldAsync(store, Other)).Should().BeFalse("it counts once it is approved");
        host.Sites.Currencies[store.Site] = Other;

        store.Subject = InventoryHost.Finance;
        host.SiteOf[InventoryHost.Finance] = store.Site;
        var approved = await store.PostAsync(new($"warehouses/{store.Store}/openings/{opening.Id}/approve"), new { });

        approved.Code.Should().Be("inventory.stock_currency_changed");
    }

    [Fact]
    public async Task The_company_settings_ask_the_stores_before_the_currency_changes()
    {
        var store = await StoreAsync(currency: null);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 5 });
        Task<Answer> ChangeAsync() => store.PutAsync(new("/api/v1/tenancy/settings"), new
        {
            legalName = "Carrières du Nord SA",
            primaryColour = "#1F4E79",
            language = "fr",
            currency = Other,
            unitSystem = "metric",
            timeZone = "Africa/Tunis",
            fiscalYearStartMonth = 1,
        });

        (await ChangeAsync()).Code.Should().Be("tenant.currency_in_use");

        await store.IssueAsync(new { itemId = item, quantity = 1 });
        (await ChangeAsync()).Status.Should().Be(HttpStatusCode.OK);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 6 });
        (await store.HeldAsync(item)).GetProperty("currency").GetString().Should().Be(Other);
    }
}
