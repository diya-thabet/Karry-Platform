namespace Karry.Modules.Inventory.Tests;

/// <summary>Which transfer, store or site a step of a test is about.</summary>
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

/// <summary>What the sender does with a prepared transfer.</summary>
public enum TransferStep
{
    Dispatch,
    Cancel,
}
