using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Who a notice reaches: the people of the company by sign-in subject; "abdel" is on the roster but has no user account.</summary>
public sealed class FakeAudiences : INoticeAudiences
{
    public const string Ghost = "abdel";

    /// <summary>The user ID of a subject, the same every time.</summary>
    public static Guid UserOf(string subject) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(subject)).AsSpan(0, 16));

    public Task<Guid?> UserIdOfAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(subject == Ghost ? null : UserOf(subject));

    public Task<IReadOnlyList<Guid>> HoldersAsync(IReadOnlyCollection<string> roles, Guid? siteId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<NoticeContact?> ContactOfAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<NoticeContact?>(null);

    public Task<string?> PhoneOfAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}
