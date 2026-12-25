namespace Karry.Modules.Inventory.Tests;

/// <summary>Which transfer, store, site or item a step of a test is about.</summary>
public readonly record struct TransferRef(Guid Id)
{
    public static implicit operator TransferRef(Guid id) => new(id);
}

/// <inheritdoc cref="TransferRef"/>
public readonly record struct StoreRef(Guid Id)
{
    public static implicit operator StoreRef(Guid id) => new(id);
}

/// <inheritdoc cref="TransferRef"/>
public readonly record struct SiteRef(Guid Id)
{
    public static implicit operator SiteRef(Guid id) => new(id);
}

/// <inheritdoc cref="TransferRef"/>
public readonly record struct ItemRef(Guid Id)
{
    public static implicit operator ItemRef(Guid id) => new(id);
}

/// <summary>A store to add on the receiving site.</summary>
public sealed record NewStore(string Name, string Kind);

/// <summary>What the sender does with a prepared transfer.</summary>
public enum TransferStep
{
    Dispatch,
    Cancel,
}
