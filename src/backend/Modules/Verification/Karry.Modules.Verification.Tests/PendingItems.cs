using Karry.Modules.Verification.Contracts;
using Karry.Testing;
using static Karry.Modules.Verification.Tests.VerificationCalls;

namespace Karry.Modules.Verification.Tests;

/// <summary>An item as a reviewer has it on screen: its company, its ID, the version shown and the record it is about.</summary>
internal sealed record Pending(Guid Tenant, Guid Id, string Version, Guid RecordId);

/// <summary>Items put up for review, and the decisions on them, sent as the company's administrator unless a test says otherwise.</summary>
internal static class PendingItems
{
    public static async Task<Pending> PendingAsync(this VerificationHost host, Guid tenant, ReviewSubmission submission)
    {
        await host.SubmitAsync(tenant, submission);
        var item = (await host.ListAsync(Queue(tenant, "?status=all"))).Single(i => RecordOf(i) == submission.RecordId);
        return new Pending(tenant, item.GetProperty("id").GetGuid(), item.GetProperty("version").GetString()!.Trim('"'), submission.RecordId);
    }

    /// <summary>The version on screen, as <c>If-Match</c> sends it.</summary>
    public static string Tag(this Pending item) => "\"" + item.Version + "\"";

    public static ApiCall Approve(this Pending item) => ApiCall.Post($"{Items}/{item.Id}/approve") with { Token = Admin(item.Tenant) };

    public static ApiCall Reject(this Pending item, string reasonCode, string comment) =>
        ApiCall.Post($"{Items}/{item.Id}/reject", new { reasonCode, comment }) with { Token = Admin(item.Tenant) };

    public static ApiCall Correct(this Pending item, object fields, string reason) =>
        ApiCall.Post($"{Items}/{item.Id}/correct", new { fields, reason }) with { Token = Recent(item.Tenant, "admin-1"), IfMatch = item.Tag() };

    public static ApiCall SecondApprove(this Pending item) => ApiCall.Post($"{Items}/{item.Id}/second-approve") with { Token = Admin(item.Tenant) };

    /// <summary>One approval of several items of the company.</summary>
    public static ApiCall ApproveAll(Guid tenant, params Pending[] items) =>
        ApiCall.Post($"{Items}/approve", new { items = items.Select(i => new { id = i.Id, version = i.Tag() }) }) with { Token = Admin(tenant) };
}
