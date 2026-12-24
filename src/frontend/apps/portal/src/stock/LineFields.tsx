import { useTranslation } from "@karry/i18n";
import { SelectField, TextAreaField, TextField } from "@karry/ui";
import type { Item } from "./api";
import { serialsOf, type ReceiptLineRow } from "./receiveDraft";

export interface LineFieldProps {
  index: number;
  row: ReceiptLineRow;
  onChange: (values: Partial<ReceiptLineRow>) => void;
}

/** The item of a line; choosing another one clears what only the first one had. */
export function ItemField({ index, row, items, onChange }: LineFieldProps & { items: readonly Item[] }) {
  const { t } = useTranslation();
  return (
    <SelectField
      label={t("portal.receive.line.item", { index })}
      value={row.itemId}
      onValueChange={(itemId) => { onChange({ itemId, pack: "", lot: "", serials: "" }); }}
      options={items.map((one) => ({ value: one.id, label: `${one.sheet.code} — ${one.sheet.name}` }))}
    />
  );
}

/** How many: the serial numbers of an item followed by them, else a quantity of the item's unit or of one of its packs. */
export function CountFields({ index, row, item, onChange }: LineFieldProps & { item: Item | undefined }) {
  const { t } = useTranslation();
  const packs = item?.sheet.packs ?? [];
  if (item?.sheet.tracking === "serial") {
    return (
      <TextAreaField
        label={t("portal.receive.line.serials", { index, count: serialsOf(row.serials).length })}
        value={row.serials}
        onChange={(e) => { onChange({ serials: e.target.value }); }}
      />
    );
  }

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
