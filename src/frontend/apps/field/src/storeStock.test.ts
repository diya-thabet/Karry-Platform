import "fake-indexeddb/auto";
import { openOfflineDb, type KarryOfflineDb, type OutboxRecord } from "@karry/offline";
import { issueCommand, type IssueLine } from "./issueRecord";
import { findStockItem } from "./stockItems";
import { afterLines, isShort, nothingHeld, shown, storeStock } from "./storeStock";
import { wasSigned } from "./storeDraft";

const itemId = "0197abcd-0000-7000-8000-00000000b001";
const oil = { id: itemId, code: "OIL-01", name: "Huile moteur", unit: "l", tracking: "lot", packs: [{ name: "Bidon", quantity: "5" }] };
const downloadedAt = "2026-12-24T10:00:00Z";
const line = (over: Partial<IssueLine> = {}): IssueLine => ({ itemId, quantity: "1", pack: null, lot: "L1", serials: [], binId: "b1", ...over });

async function tablet(): Promise<KarryOfflineDb> {
  const db = openOfflineDb(`stock-${crypto.randomUUID()}`);
  await db.stockItems.put(oil);
  await db.stock.put({
    id: "s1", warehouseId: "w1", itemId, quantity: "20.5", lots: [{ lot: "L1", quantity: "12.5" }, { lot: "L2", quantity: "8" }], serials: [],
    placed: [{ binId: "b1", lot: "L1", quantity: "12.5" }, { binId: "b1", lot: "L2", quantity: "8" }],
  });
  await db.syncState.put({ collection: "stock", cursor: "c", lastSuccessAt: downloadedAt, lastFullAt: downloadedAt });
  return db;
}

let sequence = 0;
async function signedHere(db: KarryOfflineDb, over: Partial<OutboxRecord>, warehouseId = "w1") {
  sequence += 1;
  await db.outbox.put({
    commandId: `c${String(sequence)}`, sequence, type: issueCommand, deviceTime: downloadedAt, signature: "", status: "pending", attempts: 0, code: null, flags: [], answeredAt: null, blobs: [],
    payload: { record: { issueId: `issue-${String(sequence)}`, warehouseId, lines: [{ itemId, quantity: 1, pack: "Bidon", lot: "L1", binId: "b1" }] } }, ...over,
  });
}

const left = async (db: KarryOfflineDb) => shown((await storeStock(db, "w1")).get(itemId)?.units ?? 0n);

describe("what a store tablet counts (ADR-0059 §10)", () => {
  it.each([
    ["not sent yet", { status: "pending" }, 15.5],
    ["waiting for an earlier one", { status: "waiting" }, 15.5],
    ["answered since the last download", { status: "confirmed", answeredAt: "2026-12-24T10:00:01Z" }, 15.5],
    ["in the last download", { status: "confirmed", answeredAt: "2026-12-24T09:59:59Z" }, 20.5],
    ["kept without being posted", { status: "confirmed", flags: ["NOT_POSTED"], answeredAt: "2026-12-24T10:00:01Z" }, 20.5],
    ["refused", { status: "rejected", answeredAt: "2026-12-24T10:00:01Z" }, 20.5],
  ] as const)("an issue %s", async (_name, state, expected) => {
    const db = await tablet();
    await signedHere(db, { ...state, flags: "flags" in state ? [...state.flags] : [] });
    expect(await left(db)).toBe(expected);
  });

  it("takes it from its lot and its bin, and not from another store", async () => {
    const db = await tablet();
    await signedHere(db, {});
    await signedHere(db, {}, "w2");
    const held = (await storeStock(db, "w1")).get(itemId);
    expect(held?.lots.map((one) => shown(one.units))).toEqual([7.5, 8]);
    expect(held?.placed.map((one) => shown(one.units))).toEqual([7.5, 8]);
  });

  it("is short by the lot, the bin or the lines already typed, not only by the item", async () => {
    const held = (await storeStock(await tablet(), "w1")).get(itemId) ?? nothingHeld;
    expect(isShort(held, oil, line({ quantity: "12,5" }))).toBe(false);
    expect(isShort(held, oil, line({ quantity: "13" }))).toBe(true);
    expect(isShort(held, oil, line({ binId: "b2" }))).toBe(true);
    const after = afterLines(new Map([[itemId, held]]), new Map([[itemId, oil]]), [line({ quantity: "10" })]).get(itemId) ?? nothingHeld;
    expect(isShort(after, oil, line({ quantity: "3" }))).toBe(true);
  });

  it("no longer offers a piece it has issued", async () => {
    const db = await tablet();
    const pump = "0197abcd-0000-7000-8000-00000000b002";
    await db.stockItems.put({ ...oil, id: pump, tracking: "serial", packs: [] });
    await db.stock.put({ id: "s2", warehouseId: "w1", itemId: pump, quantity: "2", lots: [], serials: [{ serial: "P1", binId: null }, { serial: "P2", binId: null }], placed: [] });
    await signedHere(db, { payload: { envelope: { recordId: "pumps" }, record: { issueId: "pumps", warehouseId: "w1", lines: [{ itemId: pump, quantity: 1, serials: ["P1"] }] } } });
    expect((await storeStock(db, "w1")).get(pump)?.serials.map((piece) => piece.serial)).toEqual(["P2"]);
    expect([await wasSigned(db, "pumps"), await wasSigned(db, "other")]).toEqual([true, false]);
  });

  it("finds an item by its label or its words, and tells a machine's label", async () => {
    const db = await tablet();
    expect(await findStockItem(db, `kri1:${itemId.replaceAll("-", "")}`)).toEqual({ kind: "label", item: oil });
    expect(await findStockItem(db, `KRI1:${"0".repeat(32)}`)).toEqual({ kind: "unknown-label" });
    expect(await findStockItem(db, `KRY1:${"A".repeat(26)}`)).toEqual({ kind: "machine-label" });
    expect(await findStockItem(db, "hui mot")).toEqual({ kind: "search", items: [oil] });
    expect(await findStockItem(db, "filtre")).toEqual({ kind: "search", items: [] });
  });
});
