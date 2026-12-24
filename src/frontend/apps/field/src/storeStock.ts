import type { KarryOfflineDb, OutboxRecord, StockItemRow, StockRow } from "@karry/offline";
import { baseUnits, issueCommand, tidy, type IssueLine, type IssueRecord } from "./issueRecord";

/** What a store holds of an item, in thousandths of its base unit; below zero when more was taken than the tablet knew of. */
export interface Held {
  units: bigint;
  lots: { lot: string; units: bigint }[];
  serials: { serial: string; binId: string | null }[];
  placed: { binId: string; lot: string | null; units: bigint }[];
}

export const nothingHeld: Held = { units: 0n, lots: [], serials: [], placed: [] };

/** The server's decimal text ("2.5"), of any length, in thousandths. */
function thousandths(text: string): bigint {
  const [whole = "0", fraction = ""] = text.split(".");
  return BigInt(whole + fraction.padEnd(3, "0").slice(0, 3));
}

/** Thousandths as a number to show. */
export const shown = (units: bigint): number => Number(units) / 1000;

const heldOf = (row: StockRow): Held => ({
  units: thousandths(row.quantity),
  lots: row.lots.map(({ lot, quantity }) => ({ lot, units: thousandths(quantity) })),
  serials: row.serials,
  placed: row.placed.map(({ binId, lot, quantity }) => ({ binId, lot, units: thousandths(quantity) })),
});

/** What is left once a line has been taken. */
export function less(held: Held, item: StockItemRow, line: IssueLine): Held {
  const units = baseUnits(item, line) ?? 0n;
  const lot = line.lot === null ? null : tidy(line.lot);
  const gone = new Set(line.serials.map(tidy));
  return {
    units: held.units - units,
    lots: held.lots.map((one) => (one.lot === lot ? { ...one, units: one.units - units } : one)),
    serials: held.serials.filter((piece) => !gone.has(piece.serial)),
    placed: held.placed.map((one) => (one.binId === line.binId && one.lot === lot ? { ...one, units: one.units - units } : one)),
  };
}

const inBin = (held: Held, line: IssueLine, lot: string | null): bigint => held.placed.find((one) => one.binId === line.binId && one.lot === lot)?.units ?? 0n;

const inLot = (held: Held, lot: string): bigint => held.lots.find((one) => one.lot === lot)?.units ?? 0n;

/** The smallest of what the tablet counts where the line takes from: the item, its lot, its bin. */
export function availableTo(held: Held, line: IssueLine): bigint {
  const lot = line.lot === null ? null : tidy(line.lot);
  const counts = [held.units, ...(lot === null ? [] : [inLot(held, lot)]), ...(line.binId === null ? [] : [inBin(held, line, lot)])];
  return counts.reduce((least, one) => (one < least ? one : least));
}

/** Whether the line takes what the tablet does not count there. A warning only: its figures may be old, and the part is in the person's hand (ADR-0059 §10). */
export function isShort(held: Held, item: StockItemRow, line: IssueLine): boolean {
  if (line.serials.length > 0) {
    return line.serials.some((serial) => !held.serials.some((piece) => piece.serial === tidy(serial) && piece.binId === line.binId));
  }

  return (baseUnits(item, line) ?? 0n) > availableTo(held, line);
}

/**
 * Whether the stock on the tablet does not have this issue taken off yet: not answered, or answered since the last
 * download (both times are the server's). One refused, or kept without being posted, took nothing off on the server.
 */
function isNotCounted(command: OutboxRecord, downloadedAt: string | null): boolean {
  if (command.status === "pending" || command.status === "waiting") {
    return true;
  }

  return command.status === "confirmed" && !command.flags.includes("NOT_POSTED")
    && (downloadedAt === null || Date.parse(command.answeredAt ?? "") >= Date.parse(downloadedAt));
}

const recordOf = (command: OutboxRecord): IssueRecord => (command.payload as { record: IssueRecord }).record;

/** The issues signed on this tablet that are in its outbox or its history. */
async function signedIssues(db: KarryOfflineDb): Promise<OutboxRecord[]> {
  return db.outbox.filter((command) => command.type === issueCommand).toArray();
}

/** Whether this issue was signed already: a draft left by a tablet that stopped just after signing must not be signed again. */
export async function wasSigned(db: KarryOfflineDb, issueId: string): Promise<boolean> {
  return (await signedIssues(db)).some((command) => recordOf(command).issueId === issueId);
}

/** What the store holds by item: what was last downloaded, less this tablet's own issues that the download does not have. */
export async function storeStock(db: KarryOfflineDb, warehouseId: string): Promise<Map<string, Held>> {
  const [rows, items, state, signedHere] = await Promise.all([
    db.stock.where("[warehouseId+itemId]").between([warehouseId, ""], [warehouseId, "\uffff"]).toArray(),
    db.stockItems.toArray(), db.syncState.get("stock"), signedIssues(db),
  ]);
  const byId = new Map(items.map((item) => [item.id, item]));
  const taken = signedHere.filter((command) => isNotCounted(command, state?.lastSuccessAt ?? null)).map(recordOf)
    .filter((record) => record.warehouseId === warehouseId).flatMap((record) => record.lines);
  const held = new Map(rows.map((row) => [row.itemId, heldOf(row)]));
  for (const line of taken) {
    const item = byId.get(line.itemId);
    if (item) {
      held.set(item.id, less(held.get(item.id) ?? nothingHeld, item, {
        itemId: item.id, quantity: String(line.quantity), pack: line.pack ?? null, lot: line.lot ?? null, serials: line.serials ?? [], binId: line.binId ?? null,
      }));
    }
  }

  return held;
}

/** What is left by item once the lines of the issue being typed are taken too. */
export function afterLines(held: ReadonlyMap<string, Held>, items: ReadonlyMap<string, StockItemRow>, lines: readonly IssueLine[]): Map<string, Held> {
  const left = new Map(held);
  for (const line of lines) {
    const item = items.get(line.itemId);
    if (item) {
      left.set(item.id, less(left.get(item.id) ?? nothingHeld, item, line));
    }
  }

  return left;
}
