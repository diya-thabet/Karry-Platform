using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace Karry.Modules.Documents.Application;

/// <summary>What a run made: reports issued, and companies whose run failed.</summary>
public sealed record ReportRun(int Issued, int Failed);

/// <summary>
/// Issues last month's report of every company whose clock says it is due (US-P3-INT-02 AC3, ADR-0053 §1): from 07:00
/// until noon, on the 1st or, if it was not made then, on a later day. One company's failure does not stop the others.
/// </summary>
public sealed partial class IssueDueReports(IServiceScopeFactory scopes, TimeProvider clock, ILogger<IssueDueReports> logger)
{
    public const int LastHour = 12;

    private static readonly LocalTime Due = new(7, 0);

    public Task<ReportRun> RunAsync(CancellationToken cancellationToken) => RunAtAsync(clock.GetUtcNow(), cancellationToken);

    public async Task<ReportRun> RunAtAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> companies;
        await using (var scope = scopes.CreateAsyncScope())
        {
            companies = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var (issued, failed) = (0, 0);
        foreach (var company in companies)
        {
            try
            {
                issued += await IssueAsync(company, now, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogFailed(logger, ex, company.Value);
            }
        }

        return new ReportRun(issued, failed);
    }

    /// <summary>The month whose report is due at <paramref name="now"/> on a company's clock; none outside the morning.</summary>
    public static DateOnly? MonthDue(string timeZone, DateTimeOffset now)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc;
        var local = Instant.FromDateTimeOffset(now).InZone(zone);
        if (local.TimeOfDay < Due || local.Hour >= LastHour)
        {
            return null;
        }

        var previous = local.Date.PlusMonths(-1);
        return new DateOnly(previous.Year, previous.Month, 1);
    }

    private async Task<bool> IssueAsync(TenantId company, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(company);
        var summary = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().FindAsync(company, cancellationToken).ConfigureAwait(false);
        if (summary is null || MonthDue(summary.TimeZone, now) is not { } month)
        {
            return false;
        }

        return await scope.ServiceProvider.GetRequiredService<MonthlyReportIssuing>().IssueIfRecordedAsync(month, cancellationToken).ConfigureAwait(false) is not null;
    }

    [LoggerMessage(EventId = 7801, Level = LogLevel.Error, Message = "Issuing the monthly report of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
