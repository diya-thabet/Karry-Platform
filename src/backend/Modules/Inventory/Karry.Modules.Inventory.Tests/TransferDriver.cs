using System.Net;
using System.Text.Json;

namespace Karry.Modules.Inventory.Tests;

/// <summary>A company with a second store on another site, and goods sent from the first to the second.</summary>
public sealed class TransferDriver
{
    private readonly InventoryHost host;

    private TransferDriver(InventoryHost host, StoreDriver sender) => (this.host, Sender) = (host, sender);

    /// <summary>The company, and the store goods leave.</summary>
    public StoreDriver Sender { get; }

    public Guid OtherSite { get; private set; }

    /// <summary>The store goods arrive in.</summary>
    public Guid Receiver { get; private set; }

    public static async Task<TransferDriver> StartAsync(InventoryHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var driver = new TransferDriver(host, await StoreDriver.StartAsync(host)) { OtherSite = host.Sites.Add() };
        driver.Receiver = await driver.AddStoreAsync(new("Carrière B", "site"));
        return driver;
    }

    public async Task<Guid> AddStoreAsync(NewStore store) =>
        (await Sender.PostAsync(new("warehouses"), new { siteId = OtherSite, name = store.Name, kind = store.Kind })).Id;

    /// <summary>A person of their own, with the storekeeper's role on one of the two sites.</summary>
    public void ActAsKeeperOf(SiteRef site)
    {
        host.SiteOf[InventoryHost.Storekeeper] = site.Id;
        Sender.Subject = InventoryHost.Storekeeper;
    }

    public Task<Answer> PrepareAsync(params object[] lines) => PrepareToAsync(Receiver, lines);

    public Task<Answer> PrepareToAsync(StoreRef to, params object[] lines) =>
        Sender.PostAsync(new("transfers"), new { fromWarehouseId = Sender.Store, toWarehouseId = to.Id, carrier = " Karry ", driver = "Ali", expectedOn = "2099-01-15", lines });

    public Task<Answer> StepAsync(TransferRef transfer, TransferStep step) => Sender.PostAsync(new($"transfers/{transfer.Id}/{(step == TransferStep.Dispatch ? "dispatch" : "cancel")}"), new { });

    public Task<Answer> ReceiveAsync(TransferRef transfer, params object[] lines) => Sender.PostAsync(new($"transfers/{transfer.Id}/receive"), new { lines });

    /// <summary>It arrives with something that was not sent.</summary>
    public Task<Answer> ReceiveWithAsync(TransferRef transfer, object[] extra, params object[] lines) =>
        Sender.PostAsync(new($"transfers/{transfer.Id}/receive"), new { lines, extra });

    /// <summary>Settled by the manager of a site, who neither sent nor received it.</summary>
    public async Task<Answer> SettleAsync(TransferRef transfer, SiteRef site, object settlement)
    {
        var before = Sender.Subject;
        host.SiteOf[InventoryHost.SiteManager] = site.Id;
        Sender.Subject = InventoryHost.SiteManager;
        var answer = await SettleAsync(transfer, settlement);
        Sender.Subject = before;
        return answer;
    }

    /// <summary>Settled by whoever acts now.</summary>
    public Task<Answer> SettleAsync(TransferRef transfer, object settlement) => Sender.PostAsync(new($"transfers/{transfer.Id}/settle"), settlement);

    public async Task<Guid> SendAsync(params object[] lines)
    {
        var transfer = (await PrepareAsync(lines)).Id;
        var sent = await StepAsync(transfer, TransferStep.Dispatch);
        return sent.Status == HttpStatusCode.OK ? transfer : throw new InvalidOperationException($"{sent.Status}: {sent.Body}");
    }

    /// <summary>What a store holds of an item and what it is worth; nothing when it never had any.</summary>
    public async Task<(decimal Quantity, decimal Value)> HeldInAsync(StoreRef store, ItemRef item)
    {
        var held = (await Sender.GetAsync(new($"warehouses/{store.Id}/stock"))).Body.GetProperty("items").EnumerateArray()
            .SingleOrDefault(one => one.GetProperty("itemId").GetGuid() == item.Id);
        return held.ValueKind == JsonValueKind.Undefined ? (0, 0) : (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal());
    }
}
