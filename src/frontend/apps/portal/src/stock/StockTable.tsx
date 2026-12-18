import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState } from "@karry/ui";
import type { StockRow } from "./api";
import { useMoney, useQuantity } from "./money";

/** What the store holds of each item, at its weighted average cost, and where it is put. */
export function StockTable({ rows, loading }: { rows: StockRow[]; loading: boolean }) {
  const { t } = useTranslation();
  const money = useMoney();
  const quantity = useQuantity();
  return (
    <DataTable<StockRow>
      caption={t("portal.storeStock.title")}
      rows={rows}
      rowKey={(row) => row.itemId}
      loading={loading}
      empty={<EmptyState title={t("portal.storeStock.none")} />}
      columns={[
        {
          key: "item",
          header: t("portal.storeStock.item"),
          cell: (row) => (
            <Link to="/stock/items/$itemId" params={{ itemId: row.itemId }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
              {row.code} — {row.name}
            </Link>
          ),
        },
        { key: "quantity", header: t("portal.storeStock.quantity"), cell: (row) => `${quantity(row.quantity)} ${t(`portal.items.unit.${row.unit}`)}` },
        { key: "average", header: t("portal.storeStock.averageCost"), cell: (row) => money(row.averageCost, row.currency) },
        { key: "value", header: t("portal.storeStock.value"), cell: (row) => money(row.value, row.currency) },
        { key: "where", header: t("portal.storeStock.where"), cell: (row) => <Where row={row} /> },
      ]}
    />
  );
}

/** The bins and lots the item is in, when the store keeps them. */
function Where({ row }: { row: StockRow }) {
  const quantity = useQuantity();
  const parts = [
    ...row.placed.map((one) => `${one.bin}${one.lot ? ` · ${one.lot}` : ""}: ${quantity(one.quantity)}`),
    ...(row.placed.length === 0 ? row.lots.map((lot) => `${lot.lot}: ${quantity(lot.quantity)}`) : []),
  ];
  return <span translate="no">{parts.length > 0 ? parts.join("; ") : "—"}</span>;
}
