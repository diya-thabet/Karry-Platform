import type { FuelCalibrationRow, KarryOfflineDb } from "./schema";

type Point = readonly [string, string];

/** A decimal text ("42.5", "1000", "0.05") as a whole number of 10^-`decimals` units, with no float on the way. */
function scaled(text: string, decimals: number): bigint {
  const [whole = "0", fraction = ""] = text.split(".");
  return BigInt(whole + fraction.padEnd(decimals, "0").slice(0, decimals));
}

/** `num / den` rounded to the nearest whole number, halves to the even one (both positive), as the server rounds. */
function roundHalfEven(num: bigint, den: bigint): bigint {
  const quotient = num / den;
  const twice = (num % den) * 2n;
  return twice > den || (twice === den && quotient % 2n === 1n) ? quotient + 1n : quotient;
}

/** Hundredths as the litres a person writes: 123456n → "1234.56". */
function litresText(hundredths: bigint): string {
  const text = hundredths.toString().padStart(3, "0");
  return `${text.slice(0, -2)}.${text.slice(-2)}`;
}

interface Row { mm: bigint; cents: bigint }

/** The two points of the table around a dip (the dip may be on either), or null outside the table. */
function segmentAround(rows: Row[], dip: bigint): [Row, Row] | null {
  const index = rows.findIndex((row, i) => i > 0 && row.mm >= dip);
  const low = rows[index - 1];
  const high = rows[index];
  return low !== undefined && high !== undefined && dip >= low.mm ? [low, high] : null;
}

/**
 * The litres a dip reads in a calibration table (ADR-0046 §2): linear between the two points around it, exact decimals,
 * rounded to 0.01 L half to even, as the server reads it (the vectors of tests/vectors/fuel-litres.json). A dip is whole
 * millimetres, as signed. Null outside the table. This is the tablet's estimate; the server stays the reader of record.
 */
export function litresAt(points: readonly Point[], dipMm: number): string | null {
  const dip = BigInt(dipMm);
  const segment = segmentAround(points.map(([cm, litres]) => ({ mm: scaled(cm, 1), cents: scaled(litres, 2) })), dip);
  if (segment === null) {
    return null;
  }

  const [low, high] = segment;
  return litresText(low.cents + roundHalfEven((dip - low.mm) * (high.cents - low.cents), high.mm - low.mm));
}

/** The table in force on a day (`YYYY-MM-DD`, the site's): the newest that has started, or undefined before the first. */
export async function calibrationInForce(db: KarryOfflineDb, storageId: string, day: string): Promise<FuelCalibrationRow | undefined> {
  const tables = await db.fuelCalibrations.where("storageId").equals(storageId).toArray();
  return tables.filter((t) => t.effectiveFrom <= day).sort((a, b) => b.effectiveFrom.localeCompare(a.effectiveFrom))[0];
}
