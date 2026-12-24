import { words, type KarryOfflineDb, type StockItemRow } from "@karry/offline";
import { labelPrefix } from "./machines";

/** What an item's QR label encodes (Inventory `ItemLabels`): this prefix and the item's identifier as 32 hexadecimal digits. */
export const itemLabelPrefix = "KRI1:";
const itemLabel = /^KRI1:([0-9A-F]{8})([0-9A-F]{4})([0-9A-F]{4})([0-9A-F]{4})([0-9A-F]{12})$/;

/** The answer to a scan or a search: the labelled item, a label that is not one of its items, or the items matching the words. */
export type ItemLookup =
  | { kind: "label"; item: StockItemRow }
  | { kind: "unknown-label" }
  | { kind: "machine-label" }
  | { kind: "search"; items: StockItemRow[] };

/** The item's identifier in its label's text; null when the text is not one. */
export function labelledItem(scanned: string): string | null {
  const parts = itemLabel.exec(scanned.trim().toUpperCase());
  return parts === null ? null : parts.slice(1).join("-").toLowerCase();
}

function matching(items: readonly StockItemRow[], text: string, limit: number): StockItemRow[] {
  const asked = words(text);
  const matches = (item: StockItemRow) => {
    const own = words(`${item.code} ${item.name}`);
    return asked.every((word) => own.some((one) => one.startsWith(word)));
  };
  return items.filter(matches).sort((a, b) => a.code.localeCompare(b.code)).slice(0, limit);
}

/** Finds an item in use on the tablet only: by its label, else by words of its code and name. */
export async function findStockItem(db: KarryOfflineDb, text: string, limit = 20): Promise<ItemLookup> {
  const typed = text.trim().toUpperCase();
  if (typed.startsWith(labelPrefix)) {
    return { kind: "machine-label" };
  }

  if (typed.startsWith(itemLabelPrefix)) {
    const id = labelledItem(typed);
    const item = id === null ? undefined : await db.stockItems.get(id);
    return item ? { kind: "label", item } : { kind: "unknown-label" };
  }

  return { kind: "search", items: matching(await db.stockItems.toArray(), text, limit) };
}
