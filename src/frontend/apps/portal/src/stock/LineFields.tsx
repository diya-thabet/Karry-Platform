import { useTranslation } from "@karry/i18n";
import { SelectField, TextAreaField, TextField } from "@karry/ui";
import type { Bin, Item } from "./api";
import { NoBin, serialsOf, type ReceiptLineRow } from "./receiveDraft";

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

/** How many: the serial numbers of an item followed by them, else a quantity in the item's unit. */
export function CountField({ index, row, item, onChange }: LineFieldProps & { item: Item | undefined }) {
  const { t } = useTranslation();
  return item?.sheet.tracking === "serial" ? (
    <TextAreaField
      label={t("portal.receive.line.serials", { index, count: serialsOf(row.serials).length })}
      value={row.serials}
      onChange={(e) => { onChange({ serials: e.target.value }); }}
    />
  ) : (
    <TextField label={t("portal.receive.line.quantity", { index })} value={row.quantity} inputMode="decimal" onChange={(e) => { onChange({ quantity: e.target.value }); }} />
  );
}

/** The pack the quantity is counted in, when the item has packs. */
export function PackField({ index, row, item, onChange }: LineFieldProps & { item: Item | undefined }) {
  const { t } = useTranslation();
  const packs = item?.sheet.tracking === "serial" ? [] : item?.sheet.packs ?? [];
  return packs.length > 0 && (
    <SelectField
      label={t("portal.receive.line.pack", { index })}
      value={row.pack}
      onValueChange={(pack) => { onChange({ pack }); }}
      options={packs.map((pack) => ({ value: pack.name, label: pack.name }))}
    />
  );
}

/** The lot as written on the goods, for an item followed by lot. */
export function LotField({ index, row, item, onChange }: LineFieldProps & { item: Item | undefined }) {
  const { t } = useTranslation();
  return item?.sheet.tracking === "lot" && <TextField label={t("portal.receive.line.lot", { index })} value={row.lot} onChange={(e) => { onChange({ lot: e.target.value }); }} />;
}

/** One of these bins, or none; nothing to choose where there is no bin. */
export function BinField({ index, row, bins, onChange }: LineFieldProps & { bins: readonly Bin[] }) {
  const { t } = useTranslation();
  return bins.length > 0 && (
    <SelectField
      label={t("portal.receive.line.bin", { index })}
      value={row.binId || NoBin}
      onValueChange={(binId) => { onChange({ binId }); }}
      options={[{ value: NoBin, label: t("portal.issues.noBin") }, ...bins.map((bin) => ({ value: bin.id, label: bin.code }))]}
    />
  );
}
