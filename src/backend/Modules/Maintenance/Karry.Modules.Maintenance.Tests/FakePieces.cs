using System.Collections.Concurrent;
using Karry.Modules.Inventory.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The pieces issued to each work order.</summary>
public sealed class FakePieces : IIssuedPieces
{
    public ConcurrentDictionary<Guid, IReadOnlyList<IssuedPiece>> Of { get; } = new();

    public Task<IReadOnlyList<IssuedPiece>> OfWorkOrderAsync(Guid workOrderId, CancellationToken cancellationToken) =>
        Task.FromResult(Of.GetValueOrDefault(workOrderId) ?? []);
}
