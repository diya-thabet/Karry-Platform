import type { KarryOfflineDb } from "@karry/offline";
import { unlock, type Session, type UnlockFailure } from "./unlock";

/** Why the second person's unlock was not accepted: the tablet's reasons, or that it is the attendant again. */
export type ReceiverFailure = UnlockFailure | "same_person";

/** What the receiver types on the attendant's tablet. */
export interface ReceiverCredentials { employeeId: string; pin: string }

const sameId = (a: string, b: string): boolean => a.trim().toLocaleLowerCase() === b.trim().toLocaleLowerCase();

/**
 * Unlocks the person who receives the fuel, on the attendant's tablet (US-P3-FUEL-03, ADR-0052): the same check as
 * the unlock screen (the server's, or the tablet's own within the offline window), with this person's own failure
 * count and lockout. The attendant's session is not touched, and a wrong PIN here never locks the attendant out. The
 * receiver must be someone else: the attendant typing their own ID, or their PIN under another ID's session, is
 * refused (`same_person`), before any request is made when the ID is the attendant's.
 */
export async function unlockReceiver(db: KarryOfflineDb, attendant: Session, credentials: ReceiverCredentials, send: typeof fetch = fetch): Promise<Session | ReceiverFailure> {
  if (sameId(credentials.employeeId, attendant.employeeId)) {
    return "same_person";
  }

  const session = await unlock(db, credentials.employeeId, credentials.pin, send);
  return typeof session !== "string" && session.userId === attendant.userId ? "same_person" : session;
}
