import type { DeskBlock, DeskNumberingRecord, KarryOfflineDb } from "@karry/offline";

/**
 * How a weighbridge desk numbers its tickets (P3.5 slice 6a, ADR-0043, ADR-0045 §11). The server checks each number at
 * issue: a final number is its block's next, given in order and once (`weighbridge.number_out_of_order`), so the desk
 * takes a number only in the transaction that keeps its ticket ({@link takeNumber}).
 */

/** A block as `GET /api/v1/weighbridge/numbering/desk` lists it. */
export interface ServerBlock { id: string; first: number; last: number; next: number; status: string }

/** The server's answer of `GET /api/v1/weighbridge/numbering/desk`. */
export interface DeskNumberingAnswer { policy: string; storedTareAllowed: boolean; blocks: ServerBlock[] }

/** A ticket's number: final, from a block, or provisional (offline, where the company allows it), never both. */
export type TicketNumber = { number: number } | { provisionalNumber: string };

/** The desk reserves another block once fewer numbers than this are left. */
export const lowWater = 10;

/** How many numbers the desk can still give from its blocks. */
export function numbersLeft(blocks: readonly DeskBlock[]): number {
  return blocks.reduce((left, b) => left + Math.max(0, b.last - b.next + 1), 0);
}

/**
 * The server's open blocks, oldest first, each at the later of the server's next number and the desk's: a number the
 * desk gave whose ticket is not uploaded yet stays given. A block the server no longer lists (used up, or voided) is gone.
 */
export function mergedBlocks(local: readonly DeskBlock[], server: readonly ServerBlock[]): DeskBlock[] {
  const given = new Map(local.map((b) => [b.id, b.next]));
  return server
    .filter((b) => b.status === "open")
    .map((b) => ({ id: b.id, first: b.first, last: b.last, next: Math.max(b.next, given.get(b.id) ?? b.next) }))
    .sort((a, b) => a.first - b.first);
}

/** A provisional number, `P-{desk}-{sequence}`: the desk is the first 8 hex digits of its device ID, as the server writes it. */
export function provisionalNumber(deviceId: string, sequence: number): string {
  return `P-${deviceId.replaceAll("-", "").slice(0, 8).toUpperCase()}-${String(sequence)}`;
}

/**
 * The desk's next number: from its oldest block with a number left; else, where the company allows it, a provisional
 * one; else null, and the desk may not sign (`online_only`, or it never heard from the server).
 */
export function nextNumber(numbering: DeskNumberingRecord | undefined, deviceId: string): TicketNumber | null {
  if (!numbering) {
    return null;
  }

  const block = numbering.blocks.find((b) => b.next <= b.last);
  if (block) {
    return { number: block.next };
  }

  return numbering.policy === "provisional_allowed" ? { provisionalNumber: provisionalNumber(deviceId, numbering.provisionalNext) } : null;
}

const sameNumber = (a: TicketNumber, b: TicketNumber) =>
  "number" in a ? "number" in b && a.number === b.number : "provisionalNumber" in b && a.provisionalNumber === b.provisionalNumber;

/** The numbering once `taken` is given: its block moves to the next number, or the provisional sequence does. */
function afterTaking(numbering: DeskNumberingRecord, taken: TicketNumber): DeskNumberingRecord {
  if ("number" in taken) {
    return { ...numbering, blocks: numbering.blocks.map((b) => (b.next === taken.number ? { ...b, next: b.next + 1 } : b)) };
  }

  return { ...numbering, provisionalNext: numbering.provisionalNext + 1 };
}

/**
 * Takes `expected` when it is still the desk's next number; call it inside the transaction that keeps the ticket, so a
 * number is never given without its ticket. False when it is no longer the next (another tab took it): sign again.
 */
export async function takeNumber(db: KarryOfflineDb, deviceId: string, expected: TicketNumber): Promise<boolean> {
  const numbering = await db.numbering.get("this");
  if (!numbering) {
    return false;
  }

  const next = nextNumber(numbering, deviceId);
  if (next === null || !sameNumber(next, expected)) {
    return false;
  }

  await db.numbering.put(afterTaking(numbering, expected));
  return true;
}
