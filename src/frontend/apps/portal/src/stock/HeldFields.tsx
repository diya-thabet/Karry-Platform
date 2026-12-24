import { useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";
import type { Bin, Item, StockRow } from "./api";
import { binsHolding } from "./issueDraft";
import { BinField, CountField, ItemField, type LineFieldProps } from "./LineFields";
import { useQuantity } from "./money";

/** What a store has to take from. */
export interface Held {
  items: readonly Item[];
  stock: readonly StockRow[];
  bins: readonly Bin[];
}

/** A line of what leaves a store: an item it holds, how many (or which serial numbers), and the lot and the bin they leave. */
export function HeldFields({ held, ...line }: LineFieldProps & { held: Held }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const { row, onChange } = line;
  const item = held.items.find((one) => one.id === row.itemId);
  const stock = held.stock.find((one) => one.itemId === row.itemId);
  const codes = binsHolding(stock, row.lot);
  return (
    <>
      <ItemField {...line} items={held.items} onChange={(values) => { onChange({ ...values, binId: "" }); }} />
      {item?.sheet.tracking === "lot" && <HeldLot {...line} lots={stock?.lots ?? []} />}
      <CountField {...line} item={item} />
      <BinField {...line} bins={held.bins.filter((bin) => codes.has(bin.code))} />
      {stock && <p className="text-text-muted">{t("portal.issues.held", { quantity: `${quantity(stock.quantity)} ${t(`portal.items.unit.${stock.unit}`)}` })}</p>}
    </>
  );
}

/** One of the lots the store still has some of. */
function HeldLot({ index, row, lots, onChange }: LineFieldProps & { lots: StockRow["lots"] }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  return (
    <SelectField
      label={t("portal.receive.line.lot", { index })}
      value={row.lot}
      onValueChange={(lot) => { onChange({ lot, binId: "" }); }}
      options={lots.filter((one) => Number(one.quantity) > 0).map((one) => ({ value: one.lot, label: `${one.lot} (${quantity(one.quantity)})` }))}
    />
  );
}
