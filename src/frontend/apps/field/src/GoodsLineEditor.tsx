import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button, TextAreaField } from "@karry/ui";
import { goodsLine, goodsLineRefused, isIncomplete } from "./goodsRecord";
import type { IssueLine } from "./issueRecord";
import { BinField, LineNote, LotField, PackField, QuantityField, type LineEditing } from "./LineFields";
import { emptyLine, type LineDraft } from "./lineDraft";

/** Pieces are counted, and numbered as far as their plates can be read. */
function PieceFields({ draft, refused, set }: LineEditing) {
  const { t } = useTranslation();
  return (
    <>
      <QuantityField draft={draft} set={set} error={refused === "quantity" ? t("field.store.receive.refused.pieces") : undefined} />
      <TextAreaField label={t("field.store.receive.serials")} value={draft.typed} error={refused === "serials" ? t("field.store.receive.refused.serials") : undefined} onChange={(e) => { set({ typed: e.target.value }); }} />
    </>
  );
}

function MeasuredFields({ item, draft, refused, set }: LineEditing) {
  const { t } = useTranslation();
  return (
    <>
      <QuantityField draft={draft} set={set} error={refused === "quantity" ? t("field.store.refused.quantity") : undefined} />
      <PackField item={item} draft={draft} set={set} />
      {item.tracking === "lot" && <LotField draft={draft} refused={refused} set={set} />}
    </>
  );
}

/** One kind of goods that arrived: how many, their lot or their numbers, and the bin they are put in. */
export function GoodsLineEditor({ item, store, others, onAdd, onBack }: {
  item: StockItemRow; store: StoreRow; others: readonly IssueLine[]; onAdd: (line: IssueLine) => void; onBack: () => void;
}) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<LineDraft>(emptyLine);
  const [tried, setTried] = useState(false);
  const line = goodsLine(item, draft);
  const refused = goodsLineRefused(item, line, others);
  const editing: LineEditing = { item, draft, refused: tried ? refused : null, set: (next) => { setDraft({ ...draft, ...next }); } };
  const hasBins = store.bins.length > 0;
  const add = () => {
    setTried(true);
    if (refused === null) {
      onAdd(line);
    }
  };

  return (
    <>
      <h2 className="text-2xl font-semibold"><span className="font-mono">{item.code}</span> {item.name}</h2>
      {item.tracking === "serial" ? <PieceFields {...editing} /> : <MeasuredFields {...editing} />}
      {hasBins && <BinField {...editing} store={store} />}
      {refused === null && isIncomplete(item, line, hasBins) && <LineNote>{t("field.store.receive.incomplete")}</LineNote>}
      <Button block onClick={add} className="min-h-16 text-xl">{t("field.store.receive.add")}</Button>
      <Button variant="secondary" onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}
