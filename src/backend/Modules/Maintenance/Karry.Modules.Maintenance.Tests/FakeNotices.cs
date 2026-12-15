using System.Collections.Concurrent;
using System.Data.Common;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What would have reached people's inboxes.</summary>
public sealed class FakeNotices : INotices
{
    public ConcurrentQueue<Notice> Published { get; } = new();

    public Task PublishAsync(DbConnection connection, DbTransaction transaction, Notice notice, CancellationToken cancellationToken)
    {
        Published.Enqueue(notice);
        return Task.CompletedTask;
    }
}
