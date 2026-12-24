import type { StockItemRow } from "@karry/offline";
import { lineRefused, namesAPieceTwice, tidy, type IssueLine } from "./issueRecord";
import type { Held } from "./storeStock";

/** What is typed for one item: pieces are ticked among those held, or typed when the tablet does not know them. */
export interface LineDraft { quantity: string; pack: string | null; lot: string; ticked: string[]; typed: string; binId: string | null }

export const emptyLine: LineDraft = { quantity: "", pack: null, lot: "", ticked: [], typed: "", binId: null };

/** The serial numbers typed, one a line. */
export const typedSerials = (typed: string): string[] => typed.split("\n").map(tidy).filter((serial) => serial !== "");

/** Whether a bin must be chosen: always but for pieces, whose bin the tablet knows unless they were typed. */
export function asksForABin(item: StockItemRow, draft: LineDraft, held: Held): boolean {
  if (item.tracking !== "serial") {
    return true;
  }

  return typedSerials(draft.typed).length > 0 || held.serials.some((piece) => piece.binId === null && draft.ticked.includes(piece.serial));
}

/** The pieces chosen, one line for each bin they are in: a line of the record names one bin. */
function pieceLines(item: StockItemRow, draft: LineDraft, held: Held): IssueLine[] {
  const pieces = [
    ...draft.ticked.map((serial) => ({ serial, binId: held.serials.find((piece) => piece.serial === serial)?.binId ?? draft.binId })),
    ...typedSerials(draft.typed).map((serial) => ({ serial, binId: draft.binId })),
  ];
  return [...new Set(pieces.map((piece) => piece.binId))].map((binId) => {
    const serials = pieces.filter((piece) => piece.binId === binId).map((piece) => piece.serial);
    return { itemId: item.id, quantity: String(serials.length), pack: null, lot: null, serials, binId };
  });
}

/** The lines of the record that the draft makes, checked or not. */
export function linesOf(item: StockItemRow, draft: LineDraft, held: Held): IssueLine[] {
  return item.tracking === "serial"
    ? pieceLines(item, draft, held)
    : [{ itemId: item.id, quantity: draft.quantity, pack: draft.pack, lot: item.tracking === "lot" ? tidy(draft.lot) : null, serials: [], binId: draft.binId }];
}

/** The field to correct before these lines can join those of the issue, or null. */
export function draftRefused(item: StockItemRow, lines: readonly IssueLine[], among: { others: readonly IssueLine[]; storeHasBins: boolean }): string | null {
  if (lines.length === 0 || namesAPieceTwice([...among.others, ...lines])) {
    return "serials";
  }

  return lines.map((line) => lineRefused(item, line, among.storeHasBins)).find((refused) => refused !== null) ?? null;
}
