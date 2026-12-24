// @vitest-environment node
import "fake-indexeddb/auto";
import { readFileSync } from "node:fs";
import { openOfflineDb, type KarryOfflineDb, type OutboxRecord, type StockItemRow } from "@karry/offline";
import { goodsCommand, goodsLine, goodsLineRefused, goodsRecord, isIncomplete, signedForHere, type GoodsForm } from "./goodsRecord";
import type { IssueLine } from "./issueRecord";
import { emptyLine, type LineDraft } from "./lineDraft";
import { storeStock } from "./storeStock";

interface Vectors { at: string; cases: { name: string; form: GoodsForm; record: unknown }[] }
const vectors = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/delivery-records.json", import.meta.url), "utf8")) as Vectors;

const item = (tracking: string): StockItemRow => ({ id: "i1", code: "OIL-01", name: "Huile", unit: "l", tracking, packs: [{ name: "Fût", quantity: "208.5" }] });
const typed = (tracking: string, over: Partial<LineDraft>): IssueLine => goodsLine(item(tracking), { ...emptyLine, binId: "b1", ...over });

describe("the goods a store tablet signs for (US-P5-INV-04, ADR-0059 §11)", () => {
  it.each(vectors.cases.map((c) => [c.name, c] as const))("builds %s member for member", (_name, c) => {
    expect(goodsRecord(c.form, new Date(vectors.at))).toEqual({ record: c.record });
  });

  it.each([
    ["supplier", { supplier: " " }], ["supplier", { supplier: "x".repeat(121) }], ["reference", { reference: "" }], ["note", { note: "x".repeat(501) }], ["lines", { lines: [] }],
  ] as const)("has no record without a right %s", (field, over) => {
    const [first] = vectors.cases as [Vectors["cases"][0]];
    expect(goodsRecord({ ...first.form, ...over }, new Date(vectors.at))).toEqual({ refused: field });
  });

  it.each([
    ["nothing", "none", { quantity: "0" }, "quantity"],
    ["finer than a thousandth", "none", { quantity: "0,001", pack: "Fût" }, "quantity"],
    ["half a piece", "serial", { quantity: "1,5" }, "quantity"],
    ["a piece twice", "serial", { quantity: "2", typed: "a\nA " }, "serials"],
    ["a number too long to keep", "serial", { quantity: "1", typed: "x".repeat(61) }, "serials"],
    ["a lot too long to keep", "lot", { quantity: "1", lot: "x".repeat(61) }, "lot"],
  ] as const)("refuses %s: the office could not put it right", (_name, tracking, over, field) => {
    expect(goodsLineRefused(item(tracking), typed(tracking, over), [])).toBe(field);
  });

  it("refuses a piece that another line has", () => {
    const line = typed("serial", { quantity: "1", typed: "sn-1" });
    expect(goodsLineRefused(item("serial"), line, [line])).toBe("serials");
  });

  it.each([
    ["no lot", "lot", { quantity: "1" }, true],
    ["a lot", "lot", { quantity: "1", lot: "l-1" }, false],
    ["fewer numbers than pieces", "serial", { quantity: "2", typed: "sn-1" }, true],
    ["a number for each piece", "serial", { quantity: "2", typed: "sn-1\nsn-2" }, false],
    ["no bin", "none", { quantity: "1", binId: null }, true],
    ["nothing left to give", "none", { quantity: "1" }, false],
  ] as const)("accepts %s, and says whether the office has something to complete", (_name, tracking, over, incomplete) => {
    const line = typed(tracking, over);
    expect(goodsLineRefused(item(tracking), line, [])).toBeNull();
    expect(isIncomplete(item(tracking), line, true)).toBe(incomplete);
  });

  it("counts pieces on their own, never by a pack", () => {
    expect(typed("serial", { quantity: "3", pack: "Fût", typed: "sn-1" })).toMatchObject({ quantity: "3", pack: null, serials: ["SN-1"] });
  });
});

describe("what a store tablet says of the goods it signed for", () => {
  const now = new Date("2026-12-24T10:00:00Z");
  let sequence = 0;
  const signed = async (db: KarryOfflineDb, over: { status?: OutboxRecord["status"]; at?: string; warehouseId?: string; itemId: string }) => {
    sequence += 1;
    const { status = "confirmed", at = "2026-12-23T08:00:00.000Z", warehouseId = "w1", itemId } = over;
    await db.outbox.put({
      commandId: `c${String(sequence)}`, sequence, type: goodsCommand, deviceTime: at, signature: "", status, attempts: 0, code: null, flags: [], answeredAt: null, blobs: [],
      payload: { record: { deliveryId: "d", warehouseId, supplier: "S", reference: "R", at, lines: [{ itemId, quantity: 5 }] } },
    });
  };

  it("names the items of the last two weeks in this store, but for a delivery the server refused, and leaves the stock as it was", async () => {
    const db = openOfflineDb(`goods-${crypto.randomUUID()}`);
    await db.stockItems.put({ ...item("none"), id: "kept" });
    await db.stock.put({ id: "s1", warehouseId: "w1", itemId: "kept", quantity: "2", lots: [], serials: [], placed: [] });
    await signed(db, { itemId: "kept", at: "2026-12-23T08:00:00.000Z" });
    await signed(db, { itemId: "kept", at: "2026-12-20T08:00:00.000Z" });
    await signed(db, { itemId: "refused", status: "rejected" });
    await signed(db, { itemId: "old", at: "2026-12-01T08:00:00.000Z" });
    await signed(db, { itemId: "elsewhere", warehouseId: "w2" });

    expect([...(await signedForHere(db, "w1", now))]).toEqual([["kept", new Date("2026-12-23T08:00:00Z")]]);
    expect((await storeStock(db, "w1")).get("kept")?.units).toBe(2000n);
  });
});
