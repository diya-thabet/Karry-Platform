import type { KarryOfflineDb, StockItemRow } from "@karry/offline";
import type { Built } from "./fuelRecords";
import { baseUnits, isNumber, issueLimits, namesAPieceTwice, recordLine, tidy, type IssueLine, type IssueRecordLine } from "./issueRecord";
import { typedSerials, type LineDraft } from "./lineDraft";

/** The record type the server's strict reader takes (Inventory `SignedDeliveryRecord`), version 1, and the command that carries it. */
export const goodsRecordType = "inventory.delivery";
export const goodsCommand = "inventory.delivery.record.v1";

/** The limits of the server's reader, as they are (a record outside them is refused for good, and a signed fact is lost). */
export const goodsLimits = { supplier: 120, reference: 60, note: 500 } as const;

export interface GoodsForm { deliveryId: string; warehouseId: string; supplier: string; reference: string; note: string; lines: readonly IssueLine[] }

export interface GoodsRecord { deliveryId: string; warehouseId: string; supplier: string; reference: string; note?: string; lines: IssueRecordLine[]; at: string }

const fits = (text: string, longest: number): boolean => text !== "" && text.length <= longest;

/** What of the form must be put right before there is a record to sign, or null. */
function formRefused({ supplier, reference, note, lines }: GoodsForm): "supplier" | "reference" | "note" | "lines" | null {
  const wrong = {
    supplier: !fits(supplier, goodsLimits.supplier),
    reference: !fits(reference, goodsLimits.reference),
    note: note.length > goodsLimits.note,
    lines: lines.length === 0 || lines.length > issueLimits.maxLines || namesAPieceTwice(lines),
  };
  return (["supplier", "reference", "note", "lines"] as const).find((field) => wrong[field]) ?? null;
}

/** The record the storekeeper signs for goods that arrived (never a price, ADR-0059 §11), or what of the form is missing. */
export function goodsRecord(typed: GoodsForm, at: Date): Built<GoodsRecord> {
  const form = { ...typed, supplier: typed.supplier.trim(), reference: typed.reference.trim(), note: typed.note.trim() };
  const refused = formRefused(form);
  if (refused !== null) {
    return { refused };
  }

  return {
    record: {
      deliveryId: form.deliveryId, warehouseId: form.warehouseId, supplier: form.supplier, reference: form.reference,
      ...(form.note === "" ? {} : { note: form.note }),
      lines: form.lines.map(recordLine), at: at.toISOString(),
    },
  };
}

/** The line of goods as typed. Pieces are counted on their own: a number plate that cannot be read is still a piece received. */
export function goodsLine(item: StockItemRow, draft: LineDraft): IssueLine {
  const pieces = item.tracking === "serial";
  const lot = item.tracking === "lot" ? tidy(draft.lot) : "";
  return {
    itemId: item.id, quantity: draft.quantity, pack: pieces ? null : draft.pack, lot: lot === "" ? null : lot,
    serials: pieces ? typedSerials(draft.typed) : [], binId: draft.binId,
  };
}

const isWhole = (units: bigint): boolean => units % 1000n === 0n;

/** Whether the quantity could be received: pieces followed by serial number are whole. */
function isCounted(item: StockItemRow, line: IssueLine): boolean {
  const units = baseUnits(item, line);
  return units !== undefined && (item.tracking !== "serial" || isWhole(units));
}

/**
 * The field of a line that the office could not put right, or null: the item and the quantity stay as signed. A lot, a
 * serial number or a bin that is missing is the office's to give ({@link isIncomplete}).
 */
export function goodsLineRefused(item: StockItemRow, line: IssueLine, others: readonly IssueLine[]): "quantity" | "lot" | "serials" | null {
  if (!isCounted(item, line)) {
    return "quantity";
  }

  if (line.lot !== null && !isNumber(line.lot)) {
    return "lot";
  }

  return line.serials.every(isNumber) && !namesAPieceTwice([...others, line]) ? null : "serials";
}

/** Whether the office has something left to give: the lot, the serial number of each piece, or the bin. A note, never a refusal. */
export function isIncomplete(item: StockItemRow, line: IssueLine, storeHasBins: boolean): boolean {
  const missing: Record<string, boolean> = {
    lot: line.lot === null,
    serial: BigInt(line.serials.length) * 1000n !== baseUnits(item, line),
  };
  return (missing[item.tracking] ?? false) || (storeHasBins && line.binId === null);
}

/** How long the tablet says that goods were signed for on it: by then the office has priced them, or closed the delivery. */
const saidForMs = 14 * 24 * 60 * 60 * 1000;

/**
 * The items this tablet signed for lately in a store, with when it last did. The tablet is not told when the office
 * prices a delivery, so this is never added to the stock shown: it says only what was signed.
 */
export async function signedForHere(db: KarryOfflineDb, warehouseId: string, now: Date): Promise<Map<string, Date>> {
  const commands = await db.outbox.filter((command) => command.type === goodsCommand && command.status !== "rejected").toArray();
  const signed = commands.map((command) => (command.payload as { record: GoodsRecord }).record)
    .filter((record) => record.warehouseId === warehouseId && now.getTime() - Date.parse(record.at) < saidForMs)
    .sort((a, b) => a.at.localeCompare(b.at));
  return new Map(signed.flatMap((record) => record.lines.map((line) => [line.itemId, new Date(record.at)] as const)));
}
