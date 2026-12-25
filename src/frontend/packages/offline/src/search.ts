import type { FieldUserRow, KarryOfflineDb, StoredAsset, TruckRow } from "./schema";

/** Lower case, accents removed, split on anything not a letter or digit: "Pelle CAT-336" → ["pelle", "cat", "336"]. */
export function words(text: string): string[] {
  return text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase().split(/[^\p{L}\p{N}]+/u).filter(Boolean);
}

/**
 * Machines matching every word typed (prefixes: "pel 33" finds "Pelle Caterpillar 336"), by code first. Reads only
 * IndexedDB: the first word narrows through the multi-entry index, the others filter.
 */
export async function searchAssets(db: KarryOfflineDb, text: string, limit = 50): Promise<StoredAsset[]> {
  const [first, ...rest] = words(text);
  if (!first) {
    return (await db.assets.orderBy("code").limit(limit).toArray());
  }

  const candidates = await db.assets.where("words").startsWith(first).distinct().toArray();
  return candidates
    .filter((asset) => rest.every((word) => asset.words.some((w) => w.startsWith(word))))
    .sort((a, b) => a.code.localeCompare(b.code))
    .slice(0, limit);
}

/**
 * A plate's search key, as the server makes it (Weighbridge `TruckRules.Key`, TC-P3-WB-016): letters and digits only,
 * accents removed, upper case, so "123 tu-4567" and "123TU4567" are the same plate.
 */
export function plateKey(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").replace(/[^\p{L}\p{N}]/gu, "").toUpperCase();
}

/**
 * The desk's trucks whose plate holds what was typed, anywhere in it (US-P3-WB-01: the weighmaster types the digits
 * they see), plates starting with it first, then in plate order. Nothing typed: no truck.
 */
export async function searchTrucks(db: KarryOfflineDb, text: string, limit = 20): Promise<TruckRow[]> {
  const key = plateKey(text);
  if (key === "") {
    return [];
  }

  const found = await db.trucks.filter((truck) => truck.plateKey.includes(key)).toArray();
  return found
    .sort((a, b) => Number(b.plateKey.startsWith(key)) - Number(a.plateKey.startsWith(key)) || a.plateKey.localeCompare(b.plateKey))
    .slice(0, limit);
}

/** The machine whose QR label carries this code (scan offline, ADR-0028 §5), or undefined. */
export async function assetByLabel(db: KarryOfflineDb, labelCode: string): Promise<StoredAsset | undefined> {
  return db.assets.where("labelCode").equals(labelCode.trim()).first();
}

/** The field user with this employee ID (case and spaces ignored as typed on the tablet), or undefined. */
export async function userByEmployeeId(db: KarryOfflineDb, employeeId: string): Promise<FieldUserRow | undefined> {
  const wanted = employeeId.trim().toUpperCase();
  return (await db.users.where("employeeId").equals(wanted).first())
    ?? (await db.users.filter((u) => u.employeeId.toUpperCase() === wanted).first());
}
