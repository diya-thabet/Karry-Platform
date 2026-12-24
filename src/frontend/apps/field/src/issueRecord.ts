import type { StockItemRow } from "@karry/offline";
import { decimalUnits, type Built } from "./fuelRecords";

/** The record type the server's strict reader takes (Inventory `SignedIssueRecord`), version 1, and the command that carries it. */
export const issueRecordType = "inventory.issue";
export const issueCommand = "inventory.issue.record.v1";

/** The limits of the server's reader, as they are (a record outside them is refused for good, and a signed fact is lost). */
export const issueLimits = { maxLines: 100, maxNumber: 60, maxReason: 500, maxUnits: 1_000_000_000_000n } as const;

/** Where the parts go; `label` is what the screen shows, kept so that a draft reads the same once the order has left the tablet. */
export interface IssueTarget { kind: "order" | "machine"; id: string; label: string }

/** A line as it was typed: a quantity of the item, or of one of its packs; for an item followed by serial number, the pieces. */
export interface IssueLine {
  itemId: string;
  quantity: string;
  pack: string | null;
  lot: string | null;
  serials: string[];
  binId: string | null;
}

export interface IssueForm { issueId: string; warehouseId: string; target: IssueTarget; reason: string; lines: readonly IssueLine[] }

export interface IssueRecordLine { itemId: string; quantity: number; pack?: string; lot?: string; serials?: string[]; binId?: string }

export interface IssueRecord {
  issueId: string; warehouseId: string; workOrderId?: string; assetId?: string; reason?: string; lines: IssueRecordLine[]; at: string;
}

/** A lot or serial number as the server compares it (Inventory `Batch.Tidy`). */
export const tidy = (number: string): string => number.trim().toUpperCase();

/** Whether a text can be a lot or a serial number. */
export const isNumber = (number: string | null): boolean => number !== null && tidy(number) !== "" && tidy(number).length <= issueLimits.maxNumber;

/** Thousandths of the base unit in one of what the quantity counts: the unit itself, or the pack; undefined for a pack the item has not. */
function factorOf(item: StockItemRow, pack: string | null): bigint | undefined {
  return pack === null ? 1000n : decimalUnits(item.packs.find((one) => one.name === pack)?.quantity ?? "", 3);
}

/** What a line takes in thousandths of the item's base unit; undefined when it is not a quantity the server can post. */
export function baseUnits(item: StockItemRow, line: Pick<IssueLine, "quantity" | "pack">): bigint | undefined {
  const typed = decimalUnits(line.quantity, 3);
  const factor = factorOf(item, line.pack);
  if (typed === undefined || factor === undefined) {
    return undefined;
  }

  const product = typed * factor;
  const units = product / 1000n;
  return units > 0n && units <= issueLimits.maxUnits && product % 1000n === 0n ? units : undefined;
}

/** Whether the pieces of a line are named, each once. */
function namesPieces(serials: readonly string[]): boolean {
  return serials.length > 0 && serials.every(isNumber) && !repeats(serials);
}

/** Whether a line says which pieces, or which lot, leave: what the item's tracking asks for. */
const identified: Record<"serials" | "lot", (item: StockItemRow, line: IssueLine) => boolean> = {
  serials: (item, line) => item.tracking !== "serial" || namesPieces(line.serials),
  lot: (item, line) => item.tracking !== "lot" || isNumber(line.lot),
};

/** The field of a line the server could never post, or null. What the stock holds is not asked: it is a warning, never a refusal (ADR-0059 §10). */
export function lineRefused(item: StockItemRow, line: IssueLine, storeHasBins: boolean): "quantity" | "lot" | "serials" | "binId" | null {
  if (!identified.serials(item, line)) {
    return "serials";
  }

  if (baseUnits(item, line) === undefined) {
    return "quantity";
  }

  if (!identified.lot(item, line)) {
    return "lot";
  }

  return storeHasBins && line.binId === null ? "binId" : null;
}

function repeats(serials: readonly string[]): boolean {
  return new Set(serials.map(tidy)).size !== serials.length;
}

/** Whether two lines name the same piece: it would leave twice, and the server posts neither. */
export function namesAPieceTwice(lines: readonly IssueLine[]): boolean {
  return repeats(lines.flatMap((line) => line.serials.map((serial) => `${line.itemId}:${tidy(serial)}`)));
}

/** A line as the server's strict reader takes it. */
export function recordLine(line: IssueLine): IssueRecordLine {
  return {
    // A JSON number: the server's reader takes no text here. Thousandths, so the nearest double prints as it was typed.
    itemId: line.itemId, quantity: Number(decimalUnits(line.quantity, 3) ?? 0n) / 1000,
    ...(line.pack === null ? {} : { pack: line.pack }),
    ...(line.lot === null ? {} : { lot: tidy(line.lot) }),
    ...(line.serials.length === 0 ? {} : { serials: line.serials.map(tidy) }),
    ...(line.binId === null ? {} : { binId: line.binId }),
  };
}

/** What of the form must be put right before there is a record to sign, or null. */
function formRefused(form: IssueForm, reason: string): "lines" | "reason" | null {
  const count = form.lines.length;
  const counted = count > 0 && count <= issueLimits.maxLines;
  if (!counted || namesAPieceTwice(form.lines)) {
    return "lines";
  }

  const explained = reason !== "" && reason.length <= issueLimits.maxReason;
  return form.target.kind === "order" || explained ? null : "reason";
}

/** The record both people sign, or what of the form is missing. Each line was checked when it was added ({@link lineRefused}). */
export function issueRecord(form: IssueForm, at: Date): Built<IssueRecord> {
  const reason = form.reason.trim();
  const refused = formRefused(form, reason);
  if (refused !== null) {
    return { refused };
  }

  return {
    record: {
      issueId: form.issueId, warehouseId: form.warehouseId,
      ...(form.target.kind === "order" ? { workOrderId: form.target.id } : { assetId: form.target.id, reason }),
      lines: form.lines.map(recordLine), at: at.toISOString(),
    },
  };
}
