import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import { holdsNone, type AdjustRow } from "./adjustDraft";
import { HeldFields, type Held } from "./HeldFields";
import { BinField, CountField, ItemField, LotField } from "./LineFields";

interface AdjustProps {
  index: number;
  row: AdjustRow;
  onChange: (values: Partial<AdjustRow>) => void;
  /** What the store has, of items no longer in use too: that is how the last of them is written off. */
  held: Held;
  /** Whether something may be found here: not in a quarantine store. */
  finds: boolean;
}

/** One line of a correction: missing or found, then the item, how many, and where. */
export function AdjustLine({ held, finds, ...line }: AdjustProps) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const ways = finds ? (["missing", "found"] as const) : (["missing"] as const);
  return (
    <>
      <SelectField label={t("portal.adjustments.way", { index })} value={row.way}
        onValueChange={(way) => { onChange({ way: way === "found" ? "found" : "missing", itemId: "", lot: "", serials: "", binId: "", unitPrice: "" }); }}
        options={ways.map((value) => ({ value, label: t(`portal.adjustments.way.${value}`) }))} />
      {row.way === "missing"
        ? <HeldFields {...line} held={{ ...held, items: held.items.filter((item) => !holdsNone(held.stock, item.id)) }} />
        : <FoundFields {...line} held={held} />}
    </>
  );
}

function FoundFields({ held, ...line }: Omit<AdjustProps, "finds">) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const items = held.items.filter((item) => !item.archived);
  const item = items.find((one) => one.id === row.itemId);
  return (
    <>
      <ItemField {...line} items={items} />
      <LotField {...line} item={item} />
      <CountField {...line} item={item} />
      {item && holdsNone(held.stock, item.id) && (
        <TextField label={t("portal.adjustments.cost", { index })} value={row.unitPrice} inputMode="decimal" onChange={(e) => { onChange({ unitPrice: e.target.value }); }} />
      )}
      <BinField {...line} bins={held.bins.filter((bin) => bin.status === "active")} />
    </>
  );
}
