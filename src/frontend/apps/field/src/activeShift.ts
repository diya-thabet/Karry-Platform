import type { KarryOfflineDb, OutboxRecord, StoredAsset } from "@karry/offline";
import { readMeterState, type MeterState } from "./meterState";

/** The running segment of an operator, with its machine and meter, as the home screen shows it ("My active shift"). */
export interface ActiveShift {
  machine: StoredAsset;
  meterId: string;
  meterKind: string;
  unit: string;
  /** The meter is failed now: the operator gives the operating time (or distance) and the end is estimated from it. */
  meterFailed: boolean;
  open: NonNullable<MeterState["open"]>;
}

const meterIdOf = (command: OutboxRecord) => {
  const meterId = (command.payload as { record?: { meterId?: unknown } }).record?.meterId;
  return typeof meterId === "string" ? meterId : null;
};

/** The meters the operator may be running: pulled with their running segment, or named by the tablet's own commands. */
async function candidateMeters(db: KarryOfflineDb, operatorId: string): Promise<Set<string>> {
  const candidates = new Set((await db.meterStates.toArray()).filter((s) => s.open?.operatorId === operatorId).map((s) => s.id));
  for (const command of await db.outbox.where("status").anyOf("pending", "waiting", "confirmed").toArray()) {
    const meterId = meterIdOf(command);
    if (meterId !== null) {
      candidates.add(meterId);
    }
  }

  return candidates;
}

/** The operator's running segment on one meter, with its machine; null when it is not theirs or the machine is unknown. */
async function activeOn(db: KarryOfflineDb, meterId: string, operatorId: string): Promise<ActiveShift | null> {
  const { open } = await readMeterState(db, meterId);
  if (open?.operatorId !== operatorId) {
    return null;
  }

  const meter = await db.meters.get(meterId);
  const machine = meter ? await db.assets.get(meter.assetId) : undefined;
  return meter && machine ? { machine, meterId, meterKind: meter.kind, unit: meter.unit, meterFailed: meter.status === "failed", open } : null;
}

/**
 * The operator's running segment on this tablet's machines, from the pulled states and the tablet's own commands
 * (US-P2-FO-04 AC1: an end starts from "My active shift"), or null.
 */
export async function findActiveShift(db: KarryOfflineDb, operatorId: string): Promise<ActiveShift | null> {
  for (const meterId of await candidateMeters(db, operatorId)) {
    const active = await activeOn(db, meterId, operatorId);
    if (active) {
      return active;
    }
  }

  return null;
}
