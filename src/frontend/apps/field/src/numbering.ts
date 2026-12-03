import { uuidv7, type DeviceRecord, type DeskNumberingRecord, type KarryOfflineDb } from "@karry/offline";
import { lowWater, mergedBlocks, numbersLeft, type DeskNumberingAnswer } from "./numberingRules";
import { deviceFetch } from "./sync";

export const deskNumberingPath = "/api/v1/weighbridge/numbering/desk";
export const numberBlocksPath = "/api/v1/weighbridge/number-blocks";

/** How a refresh of the desk's numbering ended; `skipped`: not a desk. */
export type NumberingOutcome = "ok" | "skipped" | "failed";

/** A call the desk signs: its database, its device record and how to send. */
interface DeskCall { db: KarryOfflineDb; device: DeviceRecord; send: typeof fetch }

async function fetchNumbering(call: DeskCall): Promise<DeskNumberingAnswer | null> {
  const response = await deviceFetch(call.db, call.device, "GET", deskNumberingPath, call.send);
  return response.ok ? ((await response.json()) as DeskNumberingAnswer) : null;
}

/** Reserves a block of the server's default size; the idempotency key makes a retried request reserve it once. */
async function reserveBlock(call: DeskCall): Promise<boolean> {
  const key = uuidv7();
  // Called as a plain function, never as `call.send(...)`: the browser's fetch throws "Illegal invocation" when its
  // `this` is another object (the desk never reserved a block in the browser, slice 9b).
  const { send } = call;
  const withKey: typeof fetch = (url, init) => send(url, { ...init, headers: { ...(init?.headers as Record<string, string>), "Idempotency-Key": key } });
  try {
    return (await deviceFetch(call.db, call.device, "POST", numberBlocksPath, withKey, {})).ok;
  } catch {
    // The policy and blocks already read are kept: a desk that cannot reserve may still give provisional numbers.
    return false;
  }
}

/** The answer kept, merged in one transaction with what the desk gave meanwhile. */
async function keep(db: KarryOfflineDb, answer: DeskNumberingAnswer, now: Date): Promise<void> {
  await db.transaction("rw", db.numbering, async () => {
    const local = await db.numbering.get("this");
    const record: DeskNumberingRecord = {
      id: "this",
      policy: answer.policy === "provisional_allowed" ? "provisional_allowed" : "online_only",
      storedTareAllowed: answer.storedTareAllowed,
      blocks: mergedBlocks(local?.blocks ?? [], answer.blocks),
      provisionalNext: local?.provisionalNext ?? 1,
      refreshedAt: now.toISOString(),
    };
    await db.numbering.put(record);
  });
}

/**
 * Refreshes a desk's numbering while it is online (ADR-0043, ADR-0045 §11): the company's policy, the stored-tare
 * setting and its open blocks; when fewer than {@link lowWater} numbers are left, it reserves a block first. A field
 * tablet skips it; offline, the desk keeps what it has.
 */
export async function refreshNumbering(db: KarryOfflineDb, send: typeof fetch = fetch, now: () => Date = () => new Date()): Promise<NumberingOutcome> {
  const device = await db.device.get("this");
  if (device?.role !== "weighbridge") {
    return "skipped";
  }

  const call = { db, device, send };
  try {
    let answer = await fetchNumbering(call);
    const local = (await db.numbering.get("this"))?.blocks ?? [];
    if (answer && numbersLeft(mergedBlocks(local, answer.blocks)) < lowWater && (await reserveBlock(call))) {
      answer = await fetchNumbering(call);
    }

    if (!answer) {
      return "failed";
    }

    await keep(db, answer, now());
    return "ok";
  } catch {
    return "failed";
  }
}
