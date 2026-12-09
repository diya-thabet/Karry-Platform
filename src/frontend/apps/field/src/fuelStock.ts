import { calibrationInForce, litresAt, type KarryOfflineDb } from "@karry/offline";

/** The date (`YYYY-MM-DD`) it is in a time zone at that instant: the site's calendar day, as the server reads the table in force. */
export function localDay(timeZone: string, at: Date): string {
  return new Intl.DateTimeFormat("en-CA", { timeZone, year: "numeric", month: "2-digit", day: "2-digit" }).format(at);
}

/** What a dip reads in the table the tablet keeps: litres, or why there is no figure (the record is signed and flagged either way). */
export type Estimate = { litres: string } | { none: "no_table" | "out_of_table" };

/** What the estimate needs: the storage, the site's time zone, the dip in whole millimetres and when it is read. */
export interface EstimateInput { storageId: string; timeZone: string; dipMm: number; at: Date }

/** The tablet's estimate of a dip in litres (the server stays the reader of record, ADR-0046 §2). */
export async function estimateLitres(db: KarryOfflineDb, input: EstimateInput): Promise<Estimate> {
  const table = await calibrationInForce(db, input.storageId, localDay(input.timeZone, input.at));
  if (table === undefined) {
    return { none: "no_table" };
  }

  const litres = litresAt(table.points, input.dipMm);
  return litres === null ? { none: "out_of_table" } : { litres };
}
