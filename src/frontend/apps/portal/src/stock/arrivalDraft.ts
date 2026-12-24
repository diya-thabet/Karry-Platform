import { decimal } from "./receiveDraft";
import type { ArrivedLine, ExtraGoods, Transfer, TransferLine, TransferReceipt } from "./transferApi";

export type PieceState = "good" | "damaged" | "missing";

/** What the receiver found of a line, as typed: pieces with a serial number one by one, anything else by quantity. */
export interface FoundLine {
  binId: string;
  damaged: string;
  missing: string;
  pieces: Readonly<Record<string, PieceState>>;
}

/** Something that came and was not sent; `key` only tells the rows apart on screen. */
export interface ExtraRow { key: number; what: string; quantity: string }

export const nothingFound: FoundLine = { binId: "", damaged: "", missing: "", pieces: {} };

const piecesOf = (line: TransferLine, found: FoundLine, state: PieceState) => line.serials.filter((serial) => found.pieces[serial] === state);

/** How much of a line is damaged or missing, as the API takes it. */
function counted(line: TransferLine, found: FoundLine): Pick<ArrivedLine, "damaged" | "missing" | "damagedSerials" | "missingSerials"> {
  if (line.serials.length === 0) {
    return { damaged: decimal(found.damaged) || "0", missing: decimal(found.missing) || "0" };
  }

  const [damagedSerials, missingSerials] = [piecesOf(line, found, "damaged"), piecesOf(line, found, "missing")];
  return { damaged: String(damagedSerials.length), missing: String(missingSerials.length), damagedSerials, missingSerials };
}

/** What of a line enters the stock; below zero, or not a number, when what was typed cannot be. */
export function goodOf(line: TransferLine, found: FoundLine): number {
  const { damaged, missing } = counted(line, found);
  return Number(line.quantity) - Number(damaged) - Number(missing);
}

/** What is typed for a line can be sent: it is part of what was sent, and what is good has its bin. */
export function isComplete(line: TransferLine, found: FoundLine, hasBins: boolean): boolean {
  const good = goodOf(line, found);
  return good >= 0 && (good === 0 || !hasBins || found.binId !== "");
}

/** The receipt as the API takes it; when everything arrived in good condition, only where it was put. */
export function toReceipt(transfer: Transfer, found: readonly FoundLine[], extra: readonly ExtraRow[] | null): TransferReceipt {
  const lines = transfer.lines.map((line, at) => {
    const one = found[at] ?? nothingFound;
    return { line: at, binId: one.binId || null, ...(extra ? counted(line, one) : {}) };
  });
  return extra ? { lines, extra: extra.filter((row) => row.what.trim() !== "").map(({ what, quantity }): ExtraGoods => ({ what: what.trim(), quantity: decimal(quantity) || "0" })) } : { lines };
}
