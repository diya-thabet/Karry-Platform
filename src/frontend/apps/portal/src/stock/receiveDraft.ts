import type { Item, ReceiptInput, ReceiptLineInput } from "./api";

export const MaxLines = 100;

/** The choice of a part that is not in a bin. */
export const NoBin = "none";

/** A line of the form: `key` only tells the rows apart on screen; the rest is as typed, so a decimal stays exact. */
export interface ReceiptLineRow {
  key: number;
  itemId: string;
  quantity: string;
  pack: string;
  unitPrice: string;
  lot: string;
  /** One number per line. */
  serials: string;
  binId: string;
}

export interface ReceiptDraft {
  supplier: string;
  reference: string;
  receivedOn: string;
  note: string;
  lines: ReceiptLineRow[];
}

/** Today, where the person is. */
export const today = () => new Date().toLocaleDateString("sv-SE");

export const emptyLine = (key: number): ReceiptLineRow => ({ key, itemId: "", quantity: "", pack: "", unitPrice: "", lot: "", serials: "", binId: "" });

export const emptyDraft = (): ReceiptDraft => ({ supplier: "", reference: "", receivedOn: today(), note: "", lines: [emptyLine(0)] });

/** The numbers of the cell, one to a line (or separated by commas or semicolons). */
export const serialsOf = (text: string) => text.split(/[\n,;]/).map((one) => one.trim()).filter((one) => one !== "");

const decimal = (text: string) => text.trim().replace(",", ".");

/** How many, and in what: a serial item counts its numbers; any other is as typed, in its base unit or in a pack. */
function counted(row: ReceiptLineRow, serials: string[] | null): Pick<ReceiptLineInput, "quantity" | "pack"> {
  return serials
    ? { quantity: String(serials.length), pack: null }
    : { quantity: decimal(row.quantity) || "0", pack: row.pack || null };
}

/** The line as the API takes it: what the item does not follow is left out. */
export function toLineInput(row: ReceiptLineRow, item: Item | undefined): ReceiptLineInput {
  const tracking = item?.sheet.tracking ?? "none";
  const serials = tracking === "serial" ? serialsOf(row.serials) : null;
  return {
    itemId: row.itemId,
    ...counted(row, serials),
    unitPrice: decimal(row.unitPrice) || null,
    lot: tracking === "lot" ? row.lot.trim() : null,
    serials,
    binId: row.binId === NoBin ? null : row.binId || null,
  };
}

/** The lines of a form as the API takes them. */
export const toLines = (rows: readonly ReceiptLineRow[], items: readonly Item[]) => rows.map((row) => toLineInput(row, items.find((item) => item.id === row.itemId)));

export function toInput(draft: ReceiptDraft, items: readonly Item[]): ReceiptInput {
  const { supplier, reference, receivedOn, note, lines } = draft;
  return { supplier, reference, receivedOn, note: note.trim() || null, lines: toLines(lines, items) };
}
