import { useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";
import type { Bin, Item, StockRow } from "./api";
import { binsHolding, NoBin } from "./issueDraft";
import { CountFields, ItemField, type LineFieldProps } from "./LineFields";
import { useQuantity } from "./money";

interface Held {
  items: readonly Item[];
  stock: readonly StockRow[];
  bins: readonly Bin[];
}

/** One line of parts leaving: an item the store holds, how many (or which serial numbers), and the lot and the bin they leave. */
export function IssueLine({ held, ...line }: LineFieldProps & { held: Held }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const { index, row, onChange } = line;
  const item = held.items.find((one) => one.id === row.itemId);
  const stock = held.stock.find((one) => one.itemId === row.itemId);
  const codes = binsHolding(stock, row.lot);
  const bins = held.bins.filter((bin) => codes.has(bin.code));
  return (
    <>
      <ItemField {...line} items={held.items} onChange={(values) => { onChange({ ...values, binId: "" }); }} />
      {item?.sheet.tracking === "lot" && (
        <SelectField
          label={t("portal.receive.line.lot", { index })}
          value={row.lot}
          onValueChange={(lot) => { onChange({ lot, binId: "" }); }}
          options={(stock?.lots ?? []).filter((one) => Number(one.quantity) > 0).map((one) => ({ value: one.lot, label: `${one.lot} (${quantity(one.quantity)})` }))}
        />
      )}
      <CountFields {...line} item={item} />
      {bins.length > 0 && (
        <SelectField
          label={t("portal.receive.line.bin", { index })}
          value={row.binId || NoBin}
          onValueChange={(binId) => { onChange({ binId }); }}
          options={[{ value: NoBin, label: t("portal.issues.noBin") }, ...bins.map((bin) => ({ value: bin.id, label: bin.code }))]}
        />
      )}
      {stock && <p className="text-text-muted">{t("portal.issues.held", { quantity: `${quantity(stock.quantity)} ${t(`portal.items.unit.${stock.unit}`)}` })}</p>}
    </>
  );
}
