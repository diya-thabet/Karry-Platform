using System.Linq.Expressions;
using Karry.Modules.Identity.Domain;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>
/// The subject of someone who has no sign-in of their own (a tablet PIN only): <c>user:{id}</c>. A sign-in provider never
/// issues one in this form, and it resolves only an account that has no sign-in.
/// </summary>
internal static class PlanningSubjects
{
    private const string Prefix = "user:";

    public static string Of(UserId id) => Prefix + id.Value.ToString("D");

    /// <summary>The account a subject names, whether it is a sign-in's or a planning one.</summary>
    public static Expression<Func<UserAccount, bool>> Named(string subject)
    {
        if (subject.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParse(subject.AsSpan(Prefix.Length), out var parsed))
        {
            var id = new UserId(parsed);
            return u => u.Id == id && u.Subject == null;
        }

        return u => u.Subject == subject;
    }
}
