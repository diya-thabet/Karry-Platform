using Karry.Modules.Inventory.Application;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>The checks of ADR-0057 §14, in SQL: sums of the ledger against what the stock tables hold.</summary>
internal sealed class StockAudit(InventoryDbContext db) : IStockAudit
{
    private const string Sums = "SELECT warehouse_id, item_id, SUM(quantity) AS q, SUM(value) AS v FROM inventory.stock_entries GROUP BY warehouse_id, item_id";

    private const string Differences = $"""
        SELECT 'quantity' AS kind, COALESCE(b.warehouse_id, e.warehouse_id) AS warehouse_id, COALESCE(b.item_id, e.item_id) AS item_id,
               COALESCE(e.q, 0) AS expected, COALESCE(b.quantity, 0) AS actual
          FROM inventory.stock_balances b FULL JOIN ({Sums}) e ON e.warehouse_id = b.warehouse_id AND e.item_id = b.item_id
         WHERE COALESCE(b.quantity, 0) <> COALESCE(e.q, 0)
        UNION ALL
        SELECT 'value', COALESCE(b.warehouse_id, e.warehouse_id), COALESCE(b.item_id, e.item_id), COALESCE(e.v, 0), COALESCE(b.value, 0)
          FROM inventory.stock_balances b FULL JOIN ({Sums}) e ON e.warehouse_id = b.warehouse_id AND e.item_id = b.item_id
         WHERE COALESCE(b.value, 0) <> COALESCE(e.v, 0)
        UNION ALL
        SELECT 'lot', COALESCE(l.warehouse_id, e.warehouse_id), COALESCE(l.item_id, e.item_id), COALESCE(e.q, 0), COALESCE(l.quantity, 0)
          FROM inventory.stock_lots l
          FULL JOIN (SELECT warehouse_id, item_id, lot, SUM(quantity) AS q FROM inventory.stock_entries WHERE lot IS NOT NULL GROUP BY warehouse_id, item_id, lot) e
            ON e.warehouse_id = l.warehouse_id AND e.item_id = l.item_id AND e.lot = l.lot
         WHERE COALESCE(l.quantity, 0) <> COALESCE(e.q, 0)
        UNION ALL
        SELECT 'serials', COALESCE(s.warehouse_id, e.warehouse_id), COALESCE(s.item_id, e.item_id), COALESCE(e.q, 0), COALESCE(s.n, 0)
          FROM (SELECT warehouse_id, item_id, COUNT(*) AS n FROM inventory.stock_serials GROUP BY warehouse_id, item_id) s
          FULL JOIN (SELECT warehouse_id, item_id, SUM(quantity) AS q FROM inventory.stock_entries WHERE serial IS NOT NULL GROUP BY warehouse_id, item_id) e
            ON e.warehouse_id = s.warehouse_id AND e.item_id = s.item_id
         WHERE COALESCE(s.n, 0) <> COALESCE(e.q, 0)
        UNION ALL
        SELECT 'placed', p.warehouse_id, p.item_id, COALESCE(b.quantity, 0), SUM(p.quantity)
          FROM inventory.stock_placements p
          LEFT JOIN inventory.stock_balances b ON b.warehouse_id = p.warehouse_id AND b.item_id = p.item_id
         GROUP BY p.warehouse_id, p.item_id, b.quantity
        HAVING SUM(p.quantity) > COALESCE(b.quantity, 0)
        """;

    public async Task<IReadOnlyList<StockDifference>> DifferencesAsync(CancellationToken cancellationToken) =>
        await db.Database.SqlQueryRaw<StockDifference>(Differences).ToListAsync(cancellationToken).ConfigureAwait(false);
}
