import type { KarryOfflineDb, LastRefuelRow, OutboxRecord } from "@karry/offline";
import { dispenseCommand } from "./fuelRecords";
import type { MeterState } from "./meterState";

/** A refuel of one machine as the tablet knows it. Amounts are decimal texts. */
export type KnownRefuel = Omit<LastRefuelRow, "id">;

/** A meter value and when it was seen. */
export interface MeterSeen { value: string; at: string }

interface Signed { record?: { assetId?: unknown; at?: unknown; litres?: unknown; meterId?: unknown; meterReading?: unknown } }

/** The meter and its reading of a signed refuel, when it has both. */
function ownReading(meterId: unknown, reading: unknown): Pick<KnownRefuel, "meterId" | "meterReading"> {
  if (typeof meterId !== "string") {
    return { meterId: null, meterReading: null };
  }

  return typeof reading === "number" ? { meterId, meterReading: String(reading) } : { meterId: null, meterReading: null };
}

/** The refuel a command of this tablet holds, when it is one of this machine. */
function ownRefuel(command: OutboxRecord, assetId: string): KnownRefuel | null {
  const { assetId: machine, at, litres, meterId, meterReading } = (command.payload as Signed).record ?? {};
  if (machine !== assetId) {
    return null;
  }

  return typeof at === "string" && typeof litres === "number" ? { at, litres: String(litres), ...ownReading(meterId, meterReading) } : null;
}

const latestFirst = (a: { at: string }, b: { at: string }) => Date.parse(b.at) - Date.parse(a.at);

/**
 * The machine's refuels the tablet knows, the latest first: the one pulled for the site, and those signed on this tablet,
 * sent or not. A refused command does not count.
 */
export function refuelsOf(assetId: string, pulled: LastRefuelRow | undefined, commands: readonly OutboxRecord[]): KnownRefuel[] {
  const ours = commands.filter((c) => c.status !== "rejected").map((c) => ownRefuel(c, assetId)).filter((r): r is KnownRefuel => r !== null);
  return [...(pulled ? [pulled] : []), ...ours].sort(latestFirst);
}

/**
 * The latest value seen on a meter, at the end or the start of a shift or at a refuel: what the attendant compares the
 * meter in front of them with. It is not the reference of RULE-FUEL-03, which the server takes from shift entries only.
 */
export function lastReading(meterId: string, state: MeterState, refuels: readonly KnownRefuel[]): MeterSeen | null {
  const seen: MeterSeen[] = refuels.flatMap((r) => (r.meterId === meterId && r.meterReading !== null ? [{ value: r.meterReading, at: r.at }] : []));
  if (state.lastEnd) {
    seen.push({ value: state.lastEnd.value, at: state.lastEnd.at });
  }

  if (state.open) {
    seen.push({ value: state.open.startValue, at: state.open.startedAt });
  }

  return seen.sort(latestFirst)[0] ?? null;
}

/** {@link refuelsOf} read from the tablet's database. */
export async function readRefuels(db: KarryOfflineDb, assetId: string): Promise<KnownRefuel[]> {
  const commands = await db.outbox.where("status").anyOf("pending", "waiting", "confirmed").filter((c) => c.type === dispenseCommand).toArray();
  return refuelsOf(assetId, await db.lastRefuels.get(assetId), commands);
}
