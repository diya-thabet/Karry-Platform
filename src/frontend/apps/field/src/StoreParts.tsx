import { Plus, Trash2, Warehouse } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button } from "@karry/ui";
import { issueLimits, type IssueLine } from "./issueRecord";

/** Which store of the site, or that the tablet has none yet. */
export function StoreStep({ title, stores, onChoose }: { title: string; stores: readonly StoreRow[]; onChoose: (store: StoreRow) => void }) {
  const { t } = useTranslation();
  if (stores.length === 0) {
    return <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.store.none")}</p>;
  }

  return (
    <>
      <h2 className="text-2xl font-semibold">{title}</h2>
      {stores.map((store) => (
        <Button key={store.id} block variant="secondary" onClick={() => { onChoose(store); }} className="min-h-20 justify-start text-xl">
          <Warehouse aria-hidden className="size-8" />
          {store.name}
        </Button>
      ))}
    </>
  );
}

/** The lines of a form, with what is needed to put them in words. */
export interface NamedLines { lines: readonly IssueLine[]; items: ReadonlyMap<string, StockItemRow>; store: StoreRow }

/** A line in words: how many of what, the lot or the pieces, and the bin. */
function LineText({ line, item, store }: { line: IssueLine; item: StockItemRow | undefined; store: StoreRow }) {
  const { t } = useTranslation();
  const bin = store.bins.find((one) => one.id === line.binId)?.code;
  const details = [line.lot, line.serials.join(", "), bin].filter(Boolean).join(" · ");
  return (
    <span className="flex flex-1 flex-col">
      <span className="text-lg font-semibold">{line.quantity.trim()} {line.pack ?? (item && t(`portal.items.unit.${item.unit}`))} · <span className="font-mono">{item?.code}</span> {item?.name}</span>
      {details !== "" && <span>{details}</span>}
    </span>
  );
}

/** The lines as they are signed for. */
export function SignedLines({ lines, items, store }: NamedLines) {
  return <ul className="flex flex-col gap-2">{lines.map((line, at) => <li key={at} className="flex"><LineText line={line} item={items.get(line.itemId)} store={store} /></li>)}</ul>;
}

/** The lines so far, each of which can be taken out, and the way to add another. */
export function TypedLines({ named, onChange, onAdd }: { named: NamedLines; onChange: (lines: IssueLine[]) => void; onAdd: () => void }) {
  const { t } = useTranslation();
  const { lines, items, store } = named;
  return (
    <>
      <h2 className="text-2xl font-semibold">{t("field.store.lines")}</h2>
      {lines.length === 0 && <p>{t("field.store.noLines")}</p>}
      <ul className="flex flex-col gap-2">
        {lines.map((line, at) => (
          <li key={at} className="flex items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-3">
            <LineText line={line} item={items.get(line.itemId)} store={store} />
            <Button variant="secondary" aria-label={t("field.store.removeLine", { item: items.get(line.itemId)?.code ?? "" })} onClick={() => { onChange(lines.filter((_, other) => other !== at)); }}>
              <Trash2 aria-hidden className="size-5" />
            </Button>
          </li>
        ))}
      </ul>
      <Button block variant="secondary" disabled={lines.length >= issueLimits.maxLines} onClick={onAdd} className="min-h-16 text-xl">
        <Plus aria-hidden className="size-6" />
        {t("field.store.addPart")}
      </Button>
    </>
  );
}
