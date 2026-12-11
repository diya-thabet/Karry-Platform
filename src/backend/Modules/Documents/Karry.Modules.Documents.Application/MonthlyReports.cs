using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Canonical;

namespace Karry.Modules.Documents.Application;

/// <summary>
/// What the monthly report says (US-P3-INT-02, ADR-0053): whose it is, the month on the company's clock, and every
/// figure in a fixed order. It holds no time of making, so the same month's figures give the same hash.
/// </summary>
public sealed record MonthlyReportContent
{
    public required string Company { get; init; }

    public required ReportPeriod Period { get; init; }

    /// <summary>The company's language: how it is printed, not what it says, so it is not hashed.</summary>
    public string Language { get; init; } = "fr";

    /// <summary>Ordered by code, then subject.</summary>
    public required IReadOnlyList<ReportLine> Lines { get; init; }

    /// <summary>Nothing was recorded: every figure is nought.</summary>
    public bool IsEmpty => Lines.All(l => l.Value == "0");

    /// <summary>
    /// What the method section has to say (US-P3-INT-02 AC2), as codes the reader's words come from: how a month is cut,
    /// and for each estimate, or each one that could not be made, how and why. Its inputs are among the lines.
    /// </summary>
    public IReadOnlyList<string> Method
    {
        get
        {
            List<string> method = ["period"];
            if (Has("fuel.saved_litres"))
            {
                method.Add("fuel_saved");
                method.Add(Has("fuel.saved_value") ? "fuel_value" : "fuel_no_price");
            }

            if (Lines.Any(l => l.Code == "fuel.machines_without_baseline" && l.Value != "0"))
            {
                method.Add("fuel_no_baseline");
            }

            return method;
        }
    }

    /// <summary>The content in its canonical form (RFC 8785): the same content always gives the same bytes.</summary>
    public byte[] Canonical() => JsonCanonicalizer.Canonicalize(JsonSerializer.Serialize(new
    {
        type = "monthly_report",
        company = Company,
        month = Period.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        timeZone = Period.TimeZone,
        lines = Lines.Select(line => new[] { line.Code, line.Subject ?? string.Empty, line.Value }),
    }));

    /// <summary>The content hash, <c>sha256:</c> and 64 lower-case hex digits, as the PDF and the envelope carry it.</summary>
    public string Hash() => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Canonical()));

    private bool Has(string code) => Lines.Any(l => l.Code == code);
}

/// <summary>The current company's report of a month, each figure asked of the module that owns it.</summary>
public sealed class MonthlyReportContents(IEnumerable<IReportFigures> sources, ITenantDirectory tenants, ITenantContext tenant)
{
    public async Task<MonthlyReportContent> OfAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var id = tenant.Current ?? throw new InvalidOperationException("A report belongs to a company.");
        var company = await tenants.FindAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The company is not registered.");
        var period = ReportPeriod.Of(month, company.TimeZone);
        var lines = new List<ReportLine>();
        foreach (var source in sources)
        {
            lines.AddRange(await source.ReadAsync(period, cancellationToken).ConfigureAwait(false));
        }

        return new MonthlyReportContent
        {
            Company = company.Name,
            Period = period,
            Language = company.Language,
            Lines = [.. lines.OrderBy(l => l.Code, StringComparer.Ordinal).ThenBy(l => l.Subject, StringComparer.Ordinal)],
        };
    }
}
