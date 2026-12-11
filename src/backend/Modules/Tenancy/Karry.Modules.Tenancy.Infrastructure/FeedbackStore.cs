using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Tenancy.Infrastructure;

internal sealed class FeedbackStore(TenancyDbContext db) : IFeedbackStore
{
    public void Add(Feedback feedback) => db.Feedback.Add(feedback);

    public Task<Feedback?> FindAsync(FeedbackId id, CancellationToken cancellationToken) =>
        db.Feedback.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);

    public Task<int> CountSinceAsync(string? sender, DateTimeOffset from, CancellationToken cancellationToken) =>
        db.Feedback.CountAsync(f => f.SentBy == sender && f.SentAt >= from, cancellationToken);

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
