import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button, Checkbox, SelectField, TextAreaField, TextField } from "@karry/ui";
import type { IssueLine } from "./issueRecord";
import { asksForABin, draftRefused, emptyLine, linesOf, type LineDraft } from "./lineDraft";
import { isShort, shown, type Held } from "./storeStock";

interface Shared { item: StockItemRow; held: Held; draft: LineDraft; refused: string | null; set: (next: Partial<LineDraft>) => void }

const unitOption = "unit";
const packOption = (name: string) => `pack:${name}`;

function QuantityFields({ item, draft, refused, set }: Shared) {
  const { t } = useTranslation();
  return (
    <>
      <TextField label={t("field.store.line.quantity")} inputMode="decimal" autoComplete="off" value={draft.quantity} error={refused === "quantity" ? t("field.store.refused.quantity") : undefined}
        onChange={(e) => { set({ quantity: e.target.value }); }} className="text-2xl" />
      {item.packs.length > 0 && (
        <SelectField label={t("field.store.line.countedIn")} value={draft.pack === null ? unitOption : packOption(draft.pack)}
          onValueChange={(value) => { set({ pack: value === unitOption ? null : value.slice(packOption("").length) }); }}
          options={[{ value: unitOption, label: t(`portal.items.unit.${item.unit}`) }, ...item.packs.map((pack) => ({ value: packOption(pack.name), label: `${pack.name} (${pack.quantity} ${t(`portal.items.unit.${item.unit}`)})` }))]} />
      )}
    </>
  );
}

function LotFields({ item, held, draft, refused, set }: Shared) {
  const { t } = useTranslation();
  return (
    <>
      <TextField label={t("field.store.line.lot")} autoComplete="off" autoCapitalize="characters" value={draft.lot} error={refused === "lot" ? t("field.store.refused.lot") : undefined}
        onChange={(e) => { set({ lot: e.target.value }); }} />
      <div className="flex flex-wrap gap-2">
        {held.lots.filter((one) => one.units > 0n).map((one) => (
          <Button key={one.lot} variant="secondary" onClick={() => { set({ lot: one.lot }); }}>{one.lot} · {t("field.store.held", { quantity: shown(one.units), unit: t(`portal.items.unit.${item.unit}`) })}</Button>
        ))}
      </div>
    </>
  );
}

function PieceFields({ store, held, draft, refused, set }: Shared & { store: StoreRow }) {
  const { t } = useTranslation();
  const binCode = (binId: string | null) => store.bins.find((bin) => bin.id === binId)?.code;
  const toggle = (serial: string) => { set({ ticked: draft.ticked.includes(serial) ? draft.ticked.filter((one) => one !== serial) : [...draft.ticked, serial] }); };
  return (
    <>
      {held.serials.length > 0 && (
        <fieldset className="flex flex-col gap-2">
          <legend className="text-lg font-semibold">{t("field.store.line.pieces")}</legend>
          {held.serials.map((piece) => (
            <Checkbox key={piece.serial} label={[piece.serial, binCode(piece.binId)].filter(Boolean).join(" · ")} checked={draft.ticked.includes(piece.serial)} onChange={() => { toggle(piece.serial); }} />
          ))}
        </fieldset>
      )}
      <TextAreaField label={t("field.store.line.otherPieces")} value={draft.typed} error={refused === "serials" ? t("field.store.refused.serials") : undefined} onChange={(e) => { set({ typed: e.target.value }); }} />
    </>
  );
}

function BinField({ store, draft, refused, set }: Shared & { store: StoreRow }) {
  const { t } = useTranslation();
  return (
    <SelectField label={t("field.store.line.bin")} value={draft.binId ?? ""} error={refused === "binId" ? t("field.store.refused.bin") : undefined} onValueChange={(binId) => { set({ binId }); }}
      options={store.bins.map((bin) => ({ value: bin.id, label: bin.name === null ? bin.code : `${bin.code} · ${bin.name}` }))} />
  );
}

/** One part handed over: how many or which pieces, of which lot, from which bin. More than the tablet counts is said, never refused. */
export function IssueLineEditor({ item, store, held, others, onAdd, onBack }: {
  item: StockItemRow;
  store: StoreRow;
  /** What is left of the item once the lines already added are taken. */
  held: Held;
  others: readonly IssueLine[];
  onAdd: (lines: IssueLine[]) => void;
  onBack: () => void;
}) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<LineDraft>(emptyLine);
  const [tried, setTried] = useState(false);
  const lines = linesOf(item, draft, held);
  const refused = draftRefused(item, lines, { others, storeHasBins: store.bins.length > 0 });
  const shared: Shared = { item, held, draft, refused: tried ? refused : null, set: (next) => { setDraft({ ...draft, ...next }); } };
  const add = () => {
    setTried(true);
    if (refused === null) {
      onAdd(lines);
    }
  };

  return (
    <>
      <h2 className="text-2xl font-semibold"><span className="font-mono">{item.code}</span> {item.name}</h2>
      <p>{t("field.store.held", { quantity: shown(held.units), unit: t(`portal.items.unit.${item.unit}`) })}</p>
      {item.tracking === "serial" ? <PieceFields {...shared} store={store} /> : <QuantityFields {...shared} />}
      {item.tracking === "lot" && <LotFields {...shared} />}
      {store.bins.length > 0 && asksForABin(item, draft, held) && <BinField {...shared} store={store} />}
      {refused === null && lines.some((line) => isShort(held, item, line)) && (
        <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t("field.store.short")}</p>
      )}
      <Button block onClick={add} className="min-h-16 text-xl">{t("field.store.line.add")}</Button>
      <Button variant="secondary" onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}
