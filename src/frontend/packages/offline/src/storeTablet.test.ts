import "fake-indexeddb/auto";
import { describe, expect, it } from "vitest";
import { applyChanges, openOfflineDb, type StockRow } from "./index";

describe("store tablet data (P5.4, ADR-0059 §9)", () => {
  it("keeps the stores whole at each pull and the stock by what moved, with exact quantities", async () => {
    const db = openOfflineDb(`store-${crypto.randomUUID()}`);
    const held = (row: Pick<StockRow, "id" | "quantity">): StockRow => ({ ...row, warehouseId: "w1", itemId: `i-${row.id}`, lots: [], serials: [], placed: [] });
    const store = { id: "w1", name: "Magasin", kind: "site", bins: [{ id: "b1", code: "A-01", name: null }] };
    await applyChanges(db, {
      full: true, cursor: "c1", serverTime: "2026-12-24T10:00:00Z",
      changes: {
        stores: { upserts: [store, { ...store, id: "w2" }], removes: [], replace: true },
        stockItems: { upserts: [{ id: "i-s1", code: "OIL-01", name: "Huile", unit: "l", tracking: "none", packs: [{ name: "Fût", quantity: "208.5" }] }], removes: [] },
        stock: { upserts: [held({ id: "s1", quantity: "2.5" }), held({ id: "s2", quantity: "1" })], removes: [] },
      },
    });

    await applyChanges(db, {
      full: false, cursor: "c2", serverTime: "2026-12-24T10:05:00Z",
      changes: { stores: { upserts: [store], removes: [], replace: true }, stock: { upserts: [held({ id: "s1", quantity: "0.125" })], removes: ["s2"] } },
    });

    expect((await db.stores.toArray()).map((s) => s.id)).toEqual(["w1"]);
    expect((await db.stock.toArray()).map((s) => [s.id, s.quantity])).toEqual([["s1", "0.125"]]);
    expect((await db.stock.where("[warehouseId+itemId]").equals(["w1", "i-s1"]).first())?.id).toBe("s1");
    expect(await db.stockItems.count()).toBe(1);
  });
});
