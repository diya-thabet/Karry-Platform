using System.Globalization;
using System.Text;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>A site's tickets of the days <c>From</c> to <c>To</c> (both included), on the site's clock.</summary>
public sealed record TicketExportRequest(Guid? SiteId, DateOnly? From, DateOnly? To);

/// <summary>An exported file's content: its columns, and per line the values (text, or a decimal number).</summary>
public sealed record ExportTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

/// <summary>Writes an export as a spreadsheet workbook.</summary>
public interface ITicketWorkbook
{
    byte[] Write(ExportTable table);
}

/// <summary>What an export reads beside the tickets.</summary>
public sealed record ExportSources(ITicketStore Tickets, ITruckStore Trucks, ISalesDirectory Sales, ISiteDirectory Sites);

/// <summary>
/// The tickets of a site's period for accounting (US-P3-WB-06): one line per ticket, and for an effectively reversed one
/// a second line with the quantity and amount negated, so the file's totals are what was delivered. Without read access
/// to prices on the site, the price and amount columns are not in the file at all.
/// </summary>
public sealed class TicketExporting(ExportSources sources, SiteDays days, ITicketReversalStore reversals, ICallerAccess caller)
{
    public const int MaxDays = 92;

    public const string PriceField = "sales.prices.unit-price";

    public static readonly Error PeriodInvalid = Error.Validation(
        "weighbridge.export_period_invalid", $"An export covers 1 to {MaxDays} days: give the first and the last.");

    private static readonly string[] Columns =
        ["ticket", "date", "time", "line", "truck", "customer_code", "customer_name", "customer_tax_id", "product", "quantity", "unit"];

    private static readonly string[] PriceColumns = ["unit_price", "amount", "currency"];

    public async Task<Result<ExportTable>> TableAsync(TicketExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The site first: outside the caller's sites it does not exist, whatever the request says.
        if (await SiteAsync(request.SiteId, cancellationToken).ConfigureAwait(false) is not { } site)
        {
            return SiteDays.SiteUnknown;
        }

        return PeriodOf(request) is { } period
            ? await TableOfAsync(site, period, cancellationToken).ConfigureAwait(false)
            : PeriodInvalid;
    }

    /// <summary>The site, when it exists and the caller reads its tickets.</summary>
    private async Task<SiteSummary?> SiteAsync(Guid? siteId, CancellationToken cancellationToken)
    {
        if (siteId is not { } id || !caller.Current.ScopeOf(WeighbridgePermissions.TicketsRead).CoversSite(id))
        {
            return null;
        }

        return await sources.Sites.FindAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The first and last day asked, when they make a period an export covers.</summary>
    private static (DateOnly From, DateOnly To)? PeriodOf(TicketExportRequest request)
    {
        if (request is not { From: { } from, To: { } to })
        {
            return null;
        }

        var length = to.DayNumber - from.DayNumber;
        return length is >= 0 and < MaxDays ? (from, to) : null;
    }

    private async Task<ExportTable> TableOfAsync(SiteSummary site, (DateOnly From, DateOnly To) period, CancellationToken cancellationToken)
    {
        var first = (await days.OfAsync(site.Id, period.From, cancellationToken).ConfigureAwait(false))!.Value.Day;
        var last = (await days.OfAsync(site.Id, period.To, cancellationToken).ConfigureAwait(false))!.Value.Day;
        var tickets = await sources.Tickets.OfPeriodAsync(site.Id, first.From, last.To, cancellationToken).ConfigureAwait(false);
        var reversed = await reversals.EffectiveAmongAsync([.. tickets.Select(t => t.Id)], cancellationToken).ConfigureAwait(false);
        var prices = caller.Current.FieldAccessFor(PriceField, site.Id) >= FieldAccess.Read;
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(site.TimeZone) ?? DateTimeZone.Utc;
        var names = new Names(sources, cancellationToken);
        var rows = new List<IReadOnlyList<object?>>();
        foreach (var ticket in tickets)
        {
            var line = await LineAsync(ticket, zone, names).ConfigureAwait(false);
            rows.Add(line.Cells(1m, prices));
            if (reversed.Contains(ticket.Id))
            {
                rows.Add(line.Cells(-1m, prices));
            }
        }

        return new ExportTable(prices ? [.. Columns, .. PriceColumns] : Columns, rows);
    }

    /// <summary>The table as CSV: UTF-8 with a byte order mark (for Excel), <c>;</c> separated, decimals with a point.</summary>
    public static byte[] Csv(ExportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var text = new StringBuilder();
        foreach (var row in new[] { table.Columns.Cast<object?>() }.Concat(table.Rows))
        {
            text.AppendJoin(CsvText.Separator, row.Select(value => value is decimal number ? number.ToString(CultureInfo.InvariantCulture) : CsvText.Cell((string?)value)));
            text.Append("\r\n");
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static async Task<Line> LineAsync(ScaleTicket ticket, DateTimeZone zone, Names names)
    {
        var at = Instant.FromDateTimeOffset(ticket.SecondPass.At).InZone(zone).ToDateTimeUnspecified();
        var customer = await names.CustomerAsync(ticket.Parties.CustomerId).ConfigureAwait(false);
        return new Line(ticket, at)
        {
            Plate = await names.PlateAsync(ticket.Parties.TruckId).ConfigureAwait(false),
            Customer = customer,
            Product = await names.ProductAsync(ticket.Parties.ProductId).ConfigureAwait(false),
        };
    }

    private sealed record Line(ScaleTicket Ticket, DateTime At)
    {
        public string? Plate { get; init; }

        public CustomerSummary? Customer { get; init; }

        public string? Product { get; init; }

        /// <summary>The line's values; <paramref name="sign"/> -1 for the line that takes a reversed ticket back.</summary>
        public object?[] Cells(decimal sign, bool prices)
        {
            object?[] cells =
            [
                Ticket.Number?.ToString(CultureInfo.InvariantCulture) ?? Ticket.ProvisionalNumber,
                At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                At.ToString("HH:mm", CultureInfo.InvariantCulture),
                sign > 0 ? "ticket" : "reversal",
                Plate,
                Customer?.Code,
                Customer?.LegalName,
                Customer?.TaxId,
                Product,
                sign * Ticket.Amounts.PricedQuantity,
                CustomerBasis(Ticket.Sale.Basis),
            ];
            return prices ? [.. cells, Ticket.Sale.Price.UnitPrice, sign * Ticket.Amounts.Amount, Ticket.Sale.Price.Currency] : cells;
        }

        private static string CustomerBasis(TicketBasis basis) => basis == TicketBasis.CubicMetresLoose ? "m3-loose" : "t";
    }

    /// <summary>The names the lines repeat, read once each.</summary>
    private sealed class Names(ExportSources sources, CancellationToken cancellationToken)
    {
        private readonly Dictionary<Guid, string?> plates = [];
        private readonly Dictionary<Guid, CustomerSummary?> customers = [];
        private readonly Dictionary<Guid, string?> products = [];

        public async Task<string?> PlateAsync(Guid truck)
        {
            if (!plates.TryGetValue(truck, out var plate))
            {
                plates[truck] = plate = (await sources.Trucks.FindAsync(new TruckId(truck), cancellationToken).ConfigureAwait(false))?.Plate;
            }

            return plate;
        }

        public async Task<CustomerSummary?> CustomerAsync(Guid? id)
        {
            if (id is not { } customer)
            {
                return null;
            }

            if (!customers.TryGetValue(customer, out var found))
            {
                customers[customer] = found = await sources.Sales.CustomerAsync(customer, cancellationToken).ConfigureAwait(false);
            }

            return found;
        }

        public async Task<string?> ProductAsync(Guid product)
        {
            if (!products.TryGetValue(product, out var name))
            {
                products[product] = name = (await sources.Sales.ProductAsync(product, cancellationToken).ConfigureAwait(false))?.Name;
            }

            return name;
        }
    }
}
