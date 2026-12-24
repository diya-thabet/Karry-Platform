import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button, Checkbox, TextAreaField } from "@karry/ui";
import type { IssueLine } from "./issueRecord";
import { BinField, LineNote, LotField, PackField, QuantityField, type LineEditing } from "./LineFields";
import { asksForABin, draftRefused, emptyLine, linesOf, type LineDraft } from "./lineDraft";
import { isShort, shown, type Held } from "./storeStock";

interface Shared extends LineEditing { held: Held }

function QuantityFields({ item, draft, refused, set }: Shared) {
  const { t } = useTranslation();
  return (
    <>
      <QuantityField draft={draft} set={set} error={refused === "quantity" ? t("field.store.refused.quantity") : undefined} />
      <PackField item={item} draft={draft} set={set} />
    </>
  );
}

function LotFields({ item, held, draft, refused, set }: Shared) {
  const { t } = useTranslation();
  return (
    <>
      <LotField draft={draft} refused={refused} set={set} />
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

/** What the tablet counts of the item, and that goods of it may be there before the stock counts them. */
function OnTheShelf({ item, held, signedForAt }: { item: StockItemRow; held: Held; signedForAt: Date | undefined }) {
  const { t } = useTranslation();
  return (
    <>
      <p>{t("field.store.held", { quantity: shown(held.units), unit: t(`portal.items.unit.${item.unit}`) })}</p>
      {signedForAt !== undefined && <p role="note">{t("field.store.receive.here", { at: signedForAt })}</p>}
    </>
  );
}

/** One part handed over: how many or which pieces, of which lot, from which bin. More than the tablet counts is said, never refused. */
export function IssueLineEditor({ item, store, held, signedForAt, others, onAdd, onBack }: {
  item: StockItemRow;
  store: StoreRow;
  /** What is left of the item once the lines already added are taken. */
  held: Held;
  /** When goods of this item were last signed for on this tablet: they may be on the shelf before the stock counts them. */
  signedForAt: Date | undefined;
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
      <OnTheShelf item={item} held={held} signedForAt={signedForAt} />
      {item.tracking === "serial" ? <PieceFields {...shared} store={store} /> : <QuantityFields {...shared} />}
      {item.tracking === "lot" && <LotFields {...shared} />}
      {store.bins.length > 0 && asksForABin(item, draft, held) && <BinField {...shared} store={store} />}
      {refused === null && lines.some((line) => isShort(held, item, line)) && (
        <LineNote>{t("field.store.short")}</LineNote>
      )}
      <Button block onClick={add} className="min-h-16 text-xl">{t("field.store.line.add")}</Button>
      <Button variant="secondary" onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}
