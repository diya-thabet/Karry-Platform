import type { AdjustmentInput, Item, StockRow } from "./api";
import { emptyLine, toLines, type ReceiptLineRow } from "./receiveDraft";

/** A line of the form: less than the store says (missing), or more (found). The quantity is typed without a sign. */
export interface AdjustRow extends ReceiptLineRow {
  way: "missing" | "found";
}

export const emptyAdjustLine = (key: number): AdjustRow => ({ ...emptyLine(key), way: "missing" });

/** Whether the store holds none of the item, so that what is found needs a cost: otherwise it is worth the average. */
export const holdsNone = (stock: readonly StockRow[], itemId: string) => !stock.some((row) => row.itemId === itemId && Number(row.quantity) > 0);

/** The request, each quantity with its sign, and a cost only where the store has no average. */
export function toAdjustment(draft: { reason: string; lines: readonly AdjustRow[] }, known: { items: readonly Item[]; stock: readonly StockRow[] }): AdjustmentInput {
  const lines = toLines(draft.lines, known.items).map(({ itemId = "", quantity, unitPrice, lot, serials, binId }, index) => {
    const found = draft.lines[index]?.way === "found";
    return {
      itemId,
      quantity: found ? String(quantity) : `-${String(quantity)}`,
      unitCost: found && holdsNone(known.stock, itemId) ? unitPrice ?? null : null,
      lot: lot ?? null,
      serials: serials ?? null,
      binId: binId ?? null,
    };
  });
  return { reason: draft.reason.trim(), lines };
}
