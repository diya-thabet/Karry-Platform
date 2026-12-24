import type { Bin, DeliveryLinePrice, Item, SignedLine } from "./api";
import { emptyLine, toLineInput, type ReceiptLineRow } from "./receiveDraft";

/** What the office types over a signed line: its price, and the lot, the serial numbers and the bin it corrects or completes. */
export type TypedPrices = Readonly<Record<number, Partial<ReceiptLineRow>>>;

/** A signed line as the form of a receipt shows it; a bin no longer in use is to be chosen again. */
function signedRow(line: SignedLine, at: number, bins: readonly Bin[]): ReceiptLineRow {
  const bin = bins.find((one) => one.id === line.binId && one.status === "active");
  return {
    ...emptyLine(at), itemId: line.itemId ?? "", quantity: String(line.quantity ?? ""), pack: line.pack ?? "",
    lot: line.lot ?? "", serials: (line.serials ?? []).join("\n"), binId: bin?.id ?? "",
  };
}

/** The lines as signed, with what was typed over them. */
export const pricedRows = (lines: readonly SignedLine[], bins: readonly Bin[], typed: TypedPrices): ReceiptLineRow[] =>
  lines.map((line, at) => ({ ...signedRow(line, at, bins), ...typed[at] }));

/** What is sent for each line: never the item, the quantity or the pack, which stay as signed. */
export function toPrices(rows: readonly ReceiptLineRow[], items: readonly Item[]): DeliveryLinePrice[] {
  return rows.map((row, line) => {
    const { unitPrice, lot, serials, binId } = toLineInput(row, items.find((item) => item.id === row.itemId));
    return { line, unitPrice: unitPrice ?? null, lot: lot ?? null, serials: serials ?? null, binId: binId ?? null };
  });
}
