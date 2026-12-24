import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import { LabelScanner } from "./LabelScanner";
import type { FormEnvironment } from "./StartShift";
import { findStockItem, type ItemLookup } from "./stockItems";
import { shown, type Held } from "./storeStock";

function Results({ items, held, onChoose }: { items: readonly StockItemRow[]; held: ReadonlyMap<string, Held> | null; onChoose: (item: StockItemRow) => void }) {
  const { t } = useTranslation();
  if (items.length === 0) {
    return <p>{t("field.store.item.none")}</p>;
  }

  return (
    <ul aria-label={t("field.store.item.results")} className="flex flex-col gap-2">
      {items.map((item) => (
        <li key={item.id}>
          <Button block variant="secondary" onClick={() => { onChoose(item); }} className="min-h-16 justify-start text-start">
            <span className="font-mono font-bold">{item.code}</span>
            <span className="flex-1">{item.name}</span>
            {held !== null && <span>{t("field.store.held", { quantity: shown(held.get(item.id)?.units ?? 0n), unit: t(`portal.items.unit.${item.unit}`) })}</span>}
          </Button>
        </li>
      ))}
    </ul>
  );
}

/** What the tablet answers to a scan or to typed text. */
function Answer({ lookup, held, onChoose }: { lookup: ItemLookup | null; held: ReadonlyMap<string, Held> | null; onChoose: (item: StockItemRow) => void }) {
  const { t } = useTranslation();
  switch (lookup?.kind) {
    case "unknown-label": return <p role="alert" className="font-medium text-danger">{t("field.store.item.unknownLabel")}</p>;
    case "machine-label": return <p role="alert" className="font-medium text-danger">{t("field.store.item.machineLabel")}</p>;
    case "search": return <Results items={lookup.items} held={held} onChoose={onChoose} />;
    default: return null;
  }
}

/** Finds a part: its QR label, or words of its code and name. `held` is what the store holds, null when that is not the question; one it does not hold can be chosen too (ADR-0059 §10). */
export function ItemFinder({ environment, held, onChoose, onBack }: {
  environment: FormEnvironment; held: ReadonlyMap<string, Held> | null; onChoose: (item: StockItemRow) => void; onBack: () => void;
}) {
  const { t } = useTranslation();
  const { db, scanner } = environment;
  const [text, setText] = useState("");
  const [lookup, setLookup] = useState<ItemLookup | null>(null);
  // Each keystroke looks up again: only the answer to the latest one is used.
  const latest = useRef(0);
  const look = useCallback(async (value: string) => {
    const asked = ++latest.current;
    const found = await findStockItem(db, value);
    if (asked !== latest.current) {
      return;
    }

    setLookup(found);
    if (found.kind === "label") {
      onChoose(found.item);
    }
  }, [db, onChoose]);
  useEffect(() => { void look(""); }, [look]);
  const scanned = useCallback((code: string) => {
    setText(code.trim());
    void look(code);
  }, [look]);

  return (
    <>
      <h2 className="text-2xl font-semibold">{t("field.store.item.title")}</h2>
      {scanner && <LabelScanner scanner={scanner} camera={t("field.store.item.camera")} failed={t("field.store.item.cameraFailed")} onCode={scanned} />}
      <TextField label={t("field.store.item.search")} value={text} onChange={(e) => { setText(e.target.value); void look(e.target.value); }} autoCapitalize="characters" autoComplete="off" spellCheck={false} />
      <Answer lookup={lookup} held={held} onChoose={onChoose} />
      <Button variant="secondary" onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}
