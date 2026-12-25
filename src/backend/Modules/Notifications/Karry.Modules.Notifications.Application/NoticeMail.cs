using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Application;

/// <summary>The people a notice reached for the first time, to be e-mailed as well.</summary>
public sealed record MailedNotice(TenantId Company, Guid SourceEventId, IReadOnlyDictionary<string, string> Parameters, IReadOnlyList<Guid> Recipients);

/// <summary>
/// The e-mail of a notice that is sent on its own, not in a site's digest (ADR-0053 §4): the monthly report. It carries
/// the month and a link to the portal, never a figure or a file; in French then English.
/// </summary>
public sealed class NoticeMail(INotificationStore store, ITenantDirectory tenants, IAppAddresses addresses, TimeProvider clock)
{
    public const string Kind = "report";

    public async Task QueueAsync(MailedNotice notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (await tenants.FindAsync(notice.Company, cancellationToken).ConfigureAwait(false) is not { } company)
        {
            return;
        }

        var month = notice.Parameters.GetValueOrDefault("month", string.Empty);
        var link = new Uri(addresses.PortalFor(company.Slug), "/reports");
        var text = $"Le rapport mensuel de {month} est disponible : {link}\n\n---\n\nThe monthly report of {month} is available: {link}";
        foreach (var person in notice.Recipients)
        {
            var key = $"{Kind}:{person:N}:{notice.SourceEventId:N}";
            store.Add(EmailDelivery.Queue(clock, notice.Company, new EmailDraft(person, Kind, key, $"Karry · rapport mensuel {month}", text)));
        }
    }
}
