import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { SelectField, TextField } from "@karry/ui";
import { issueLimits } from "./issueRecord";
import type { LineDraft } from "./lineDraft";

/** A line being typed, given out or received: its item, and how to change it. */
export interface LineEditing { item: StockItemRow; draft: LineDraft; refused: string | null; set: (next: Partial<LineDraft>) => void }

const unitOption = "unit";
const packOption = (name: string) => `pack:${name}`;

export function QuantityField({ draft, set, error }: Pick<LineEditing, "draft" | "set"> & { error: string | undefined }) {
  const { t } = useTranslation();
  return <TextField label={t("field.store.line.quantity")} inputMode="decimal" autoComplete="off" value={draft.quantity} error={error} onChange={(e) => { set({ quantity: e.target.value }); }} className="text-2xl" />;
}

/** The unit or the pack the quantity counts; nothing for an item without packs. */
export function PackField({ item, draft, set }: Pick<LineEditing, "item" | "draft" | "set">) {
  const { t } = useTranslation();
  const unit = t(`portal.items.unit.${item.unit}`);
  if (item.packs.length === 0) {
    return null;
  }

  return (
    <SelectField label={t("field.store.line.countedIn")} value={draft.pack === null ? unitOption : packOption(draft.pack)}
      onValueChange={(value) => { set({ pack: value === unitOption ? null : value.slice(packOption("").length) }); }}
      options={[{ value: unitOption, label: unit }, ...item.packs.map((pack) => ({ value: packOption(pack.name), label: `${pack.name} (${pack.quantity} ${unit})` }))]} />
  );
}

export function LotField({ draft, refused, set }: Pick<LineEditing, "draft" | "refused" | "set">) {
  const { t } = useTranslation();
  return (
    <TextField label={t("field.store.line.lot")} autoComplete="off" autoCapitalize="characters" maxLength={issueLimits.maxNumber} value={draft.lot}
      error={refused === "lot" ? t("field.store.refused.lot") : undefined} onChange={(e) => { set({ lot: e.target.value }); }} />
  );
}

export function BinField({ store, draft, refused, set }: Pick<LineEditing, "draft" | "refused" | "set"> & { store: StoreRow }) {
  const { t } = useTranslation();
  return (
    <SelectField label={t("field.store.line.bin")} value={draft.binId ?? ""} error={refused === "binId" ? t("field.store.refused.bin") : undefined} onValueChange={(binId) => { set({ binId }); }}
      options={store.bins.map((bin) => ({ value: bin.id, label: bin.name === null ? bin.code : `${bin.code} · ${bin.name}` }))} />
  );
}

/** Something the person should know before they add the line; it refuses nothing. */
export function LineNote({ children }: { children: string }) {
  return <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{children}</p>;
}
