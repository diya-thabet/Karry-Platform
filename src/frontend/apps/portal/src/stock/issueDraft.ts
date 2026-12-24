import type { Issue, IssueInput, Item, StockReturn, StockRow } from "./api";
import { targetInput, type PartsTarget } from "./partsTarget";
import { emptyLine, toLines, type ReceiptLineRow } from "./receiveDraft";

export interface IssueDraft extends PartsTarget {
  reason: string;
  /** The lines of a receipt, of which an issue has no price: a part leaves at what the store says it is worth. */
  lines: ReceiptLineRow[];
}

export const emptyIssue = (): IssueDraft => ({ target: "order", workOrderId: "", assetId: "", reason: "", lines: [emptyLine(0)] });

export function toIssue(draft: IssueDraft, items: readonly Item[]): IssueInput {
  return {
    ...targetInput(draft),
    reason: draft.target === "machine" ? draft.reason.trim() || null : null,
    lines: toLines(draft.lines, items).map(({ itemId = "", quantity, pack, lot, serials, binId }) => ({ itemId, quantity: quantity ?? "0", pack: pack ?? null, lot: lot ?? null, serials: serials ?? null, binId: binId ?? null })),
  };
}

/** The codes of the bins the item is in, of one lot when it has one. */
export const binsHolding = (row: StockRow | undefined, lot: string) => new Set((row?.placed ?? []).filter((one) => lot === "" || one.lot === lot).map((one) => one.bin));

const exact = (value: number) => Math.round(value * 1000) / 1000;

/** A line of an issue with what of it is still out: how many, and which serial numbers. */
export interface LineOut {
  /** Its place on the issue, which is how a return names it. */
  line: number;
  itemCode: string;
  unit: string;
  issued: number;
  out: number;
  tracked: boolean;
  serialsOut: string[];
}

/** What is still out of each line of the issue, once its returns are counted. */
export function linesOut(issue: Issue, returns: readonly StockReturn[]): LineOut[] {
  const back = returns.filter((one) => one.issueId === issue.id).flatMap((one) => one.lines);
  return issue.lines.map((issued, line) => {
    const returned = back.filter((one) => Number(one.line) === line);
    const serials = issued.serials ?? [];
    const serialsBack = new Set(returned.flatMap((one) => one.serials ?? []));
    return {
      line,
      itemCode: issued.itemCode,
      unit: issued.unit,
      issued: Number(issued.quantity),
      out: exact(Number(issued.quantity) - returned.reduce((sum, one) => sum + Number(one.quantity), 0)),
      tracked: serials.length > 0,
      serialsOut: serials.filter((serial) => !serialsBack.has(serial)),
    };
  });
}
