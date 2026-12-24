using Karry.Modules.Inventory.Application;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>The checks of ADR-0057 §14, in SQL: sums of the ledger against what the stock tables hold, and returns against their issues.</summary>
internal sealed class StockAudit(InventoryDbContext db) : IStockAudit
{
    private const string Sums = "SELECT warehouse_id, item_id, SUM(quantity) AS q, SUM(value) AS v FROM inventory.stock_entries GROUP BY warehouse_id, item_id";

    /// <summary>What came back of each line of an issue, against what left on it.</summary>
    private const string Returned = """
        SELECT i.warehouse_id, i.id AS issue_id, (l.line ->> 'Quantity')::numeric AS issued, (l.line ->> 'Value')::numeric AS issued_value,
               SUM((b.line ->> 'Quantity')::numeric) AS returned, SUM((b.line ->> 'Value')::numeric) AS returned_value
          FROM inventory.stock_returns r
          CROSS JOIN LATERAL jsonb_array_elements(r.lines) AS b(line)
          JOIN inventory.stock_issues i ON i.id = r.issue_id
          JOIN LATERAL jsonb_array_elements(i.lines) WITH ORDINALITY AS l(line, place) ON l.place = (b.line ->> 'Line')::int + 1
         GROUP BY i.warehouse_id, i.id, l.place, l.line
        """;

    /// <summary>The two sides of every transfer: what it did to the stores or was written off, and what of it is on the road. Together they are nothing (ADR-0060 §13).</summary>
    private const string Moved = """
        SELECT t.id, t.from_id, t.status, m.item_id, SUM(m.stores) AS stores, SUM(m.road) AS road, SUM(m.stores_value) AS stores_value, SUM(m.road_value) AS road_value
          FROM inventory.stock_transfers t
          JOIN (SELECT document_id AS transfer_id, item_id, quantity AS stores, value AS stores_value, 0 AS road, 0 AS road_value
                  FROM inventory.stock_entries WHERE document_kind = 'transfer'
                UNION ALL
                SELECT l.id, (l.lines -> (s.settled ->> 'Line')::int ->> 'ItemId')::uuid, (s.settled ->> 'Quantity')::numeric, (s.settled ->> 'Value')::numeric, 0, 0
                  FROM inventory.stock_transfers l CROSS JOIN LATERAL jsonb_array_elements(l.settlements) AS s(settled)
                 WHERE (s.settled ->> 'Outcome')::int = 3
                UNION ALL
                SELECT transfer_id, item_id, 0, 0, quantity, value FROM inventory.transit_entries) m ON m.transfer_id = t.id
         GROUP BY t.id, t.from_id, t.status, m.item_id
        """;

    private const string Costs = """
        SELECT i.id, i.warehouse_id, SUM((l.line ->> 'Value')::numeric) AS total
          FROM inventory.stock_issues i CROSS JOIN LATERAL jsonb_array_elements(i.lines) AS l(line)
         WHERE i.issued_at >= {0} AND i.issued_at < {1}
         GROUP BY i.id, i.warehouse_id
        UNION ALL
        SELECT r.id, r.warehouse_id, -SUM((l.line ->> 'Value')::numeric)
          FROM inventory.stock_returns r CROSS JOIN LATERAL jsonb_array_elements(r.lines) AS l(line)
         WHERE r.returned_at >= {0} AND r.returned_at < {1}
         GROUP BY r.id, r.warehouse_id
        """;

    private const string Differences = $"""
        SELECT 'quantity' AS kind, COALESCE(b.warehouse_id, e.warehouse_id) AS warehouse_id, COALESCE(b.item_id, e.item_id) AS subject_id,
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
        UNION ALL
        SELECT 'placed-lot', p.warehouse_id, p.item_id, COALESCE(l.quantity, 0), SUM(p.quantity)
          FROM inventory.stock_placements p
          LEFT JOIN inventory.stock_lots l ON l.warehouse_id = p.warehouse_id AND l.item_id = p.item_id AND l.lot = p.lot
         WHERE p.lot <> ''
         GROUP BY p.warehouse_id, p.item_id, p.lot, l.quantity
        HAVING SUM(p.quantity) > COALESCE(l.quantity, 0)
        UNION ALL
        SELECT 'empty-value', warehouse_id, item_id, 0, value FROM inventory.stock_balances WHERE quantity = 0 AND value <> 0
        UNION ALL
        SELECT 'returned', warehouse_id, issue_id, issued, returned FROM ({Returned}) r WHERE returned > issued
        UNION ALL
        SELECT 'returned-value', warehouse_id, issue_id, issued_value, returned_value FROM ({Returned}) r
         WHERE returned_value > issued_value OR (returned = issued AND returned_value <> issued_value)
        UNION ALL
        SELECT 'transfer', from_id, id, -stores, road FROM ({Moved}) m WHERE road <> -stores
        UNION ALL
        SELECT 'transfer-value', from_id, id, -stores_value, road_value FROM ({Moved}) m WHERE road_value <> -stores_value
        UNION ALL
        SELECT 'on-road', from_id, id, 0, road FROM ({Moved}) m WHERE road < 0 OR (status NOT IN (3, 5) AND (road <> 0 OR road_value <> 0))
        """;

    public async Task<IReadOnlyList<StockDifference>> DifferencesAsync(CancellationToken cancellationToken) =>
        await db.Database.SqlQueryRaw<StockDifference>(Differences).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<PostedCost>> PostedCostsAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken) =>
        await db.Database.SqlQueryRaw<PostedCost>(Costs, from, until).ToListAsync(cancellationToken).ConfigureAwait(false);
}
