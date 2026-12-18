import { Trash2 } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, SelectField, TextAreaField, TextField } from "@karry/ui";
import type { Bin, Item } from "./api";
import { serialsOf, type ReceiptLineRow } from "./receiveDraft";

interface LineProps {
  index: number;
  row: ReceiptLineRow;
  item: Item | undefined;
  choices: { items: readonly Item[]; bins: readonly Bin[] };
  onChange: (values: Partial<ReceiptLineRow>) => void;
  onRemove: (() => void) | null;
}

/** One line of goods received: the item, how many (or which serial numbers), what each cost, the lot and the bin it needs. */
export function ReceiveLine({ index, row, item, choices, onChange, onRemove }: LineProps) {
  const { t } = useTranslation();
  const tracking = item?.sheet.tracking ?? "none";
  const bins = choices.bins.filter((bin) => bin.status === "active");
  return (
    <li className="flex flex-wrap items-end gap-3">
      <SelectField
        label={t("portal.receive.line.item", { index })}
        value={row.itemId}
        onValueChange={(itemId) => { onChange({ itemId, pack: "", lot: "", serials: "" }); }}
        options={choices.items.map((one) => ({ value: one.id, label: `${one.sheet.code} — ${one.sheet.name}` }))}
      />
      {tracking === "serial" ? (
        <TextAreaField
          label={t("portal.receive.line.serials", { index, count: serialsOf(row.serials).length })}
          value={row.serials}
          onChange={(e) => { onChange({ serials: e.target.value }); }}
        />
      ) : (
        <Counted index={index} row={row} item={item} onChange={onChange} />
      )}
      <TextField label={t("portal.receive.line.price", { index })} value={row.unitPrice} inputMode="decimal" onChange={(e) => { onChange({ unitPrice: e.target.value }); }} />
      {tracking === "lot" && <TextField label={t("portal.receive.line.lot", { index })} value={row.lot} onChange={(e) => { onChange({ lot: e.target.value }); }} />}
      {bins.length > 0 && (
        <SelectField
          label={t("portal.receive.line.bin", { index })}
          value={row.binId}
          onValueChange={(binId) => { onChange({ binId }); }}
          options={bins.map((bin) => ({ value: bin.id, label: bin.code }))}
        />
      )}
      {onRemove && (
        <Button type="button" variant="secondary" aria-label={t("portal.receive.line.remove", { index })} onClick={onRemove}>
          <Trash2 aria-hidden className="size-4" />
        </Button>
      )}
    </li>
  );
}

/** How many, of the item's unit or of one of its packs. */
function Counted({ index, row, item, onChange }: Pick<LineProps, "index" | "row" | "item" | "onChange">) {
  const { t } = useTranslation();
  const packs = item?.sheet.packs ?? [];
  return (
    <>
      <TextField label={t("portal.receive.line.quantity", { index })} value={row.quantity} inputMode="decimal" onChange={(e) => { onChange({ quantity: e.target.value }); }} />
      {packs.length > 0 && (
        <SelectField
          label={t("portal.receive.line.pack", { index })}
          value={row.pack}
          onValueChange={(pack) => { onChange({ pack }); }}
          options={packs.map((pack) => ({ value: pack.name, label: pack.name }))}
        />
      )}
    </>
  );
}
