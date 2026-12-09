import "fake-indexeddb/auto";
import { readFileSync } from "node:fs";
import { beforeEach, describe, expect, it } from "vitest";
import { applyChanges, openOfflineDb, type KarryOfflineDb } from "./index";
import { calibrationInForce, litresAt } from "./fuel";

const vectors = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/fuel-litres.json", import.meta.url), "utf8")) as {
  table: [string, string][];
  cases: { dipMm: number; litres: string | null }[];
};

describe("the tablet's estimate of a dip in litres", () => {
  it.each(vectors.cases.map((c) => [c.dipMm, c.litres] as const))("reads %i mm as the server does (%s)", (dipMm, litres) => {
    expect(litresAt(vectors.table, dipMm)).toBe(litres);
  });

  it("rounds a half to the even hundredth, never through a float", () => {
    // 0.05 L per cm: 1 mm is 0.005 L (half to even: 0.00), 3 mm 0.015 (0.02), 5 mm 0.025 (0.02), 7 mm 0.035 (0.04).
    const table: [string, string][] = [["0", "0"], ["1", "0.05"]];
    expect([1, 3, 5, 7].map((mm) => litresAt(table, mm))).toEqual(["0.00", "0.02", "0.02", "0.04"]);
  });

  it("has no estimate for an empty table", () => {
    expect(litresAt([], 100)).toBeNull();
  });
});

describe("the table in force", () => {
  let db: KarryOfflineDb;
  beforeEach(async () => {
    db = openOfflineDb(`fuel-${crypto.randomUUID()}`);
    await db.fuelCalibrations.bulkPut([
      { id: "c1", storageId: "s1", number: 1, effectiveFrom: "2026-01-02", points: [["0", "0"], ["100", "1000"]] },
      { id: "c2", storageId: "s1", number: 2, effectiveFrom: "2026-06-01", points: [["0", "0"], ["100", "990"]] },
      { id: "c3", storageId: "s2", number: 1, effectiveFrom: "2026-01-02", points: [["0", "0"], ["100", "500"]] },
    ]);
  });

  it("is the newest table that has started, of this storage", async () => {
    expect((await calibrationInForce(db, "s1", "2026-05-31"))?.number).toBe(1);
    expect((await calibrationInForce(db, "s1", "2026-06-01"))?.number).toBe(2);
    expect(await calibrationInForce(db, "s1", "2026-01-01")).toBeUndefined();
    expect(await calibrationInForce(db, "none", "2026-12-01")).toBeUndefined();
  });

  it("comes with the pull: a snapshot keeps the storages and tables, and a removed storage goes", async () => {
    await applyChanges(db, {
      full: true, cursor: "c1", serverTime: "2026-12-09T08:00:00Z",
      changes: {
        fuelStorages: { upserts: [{ id: "s1", code: "T-01", kind: "tank", product: "diesel", name: "Cuve", capacityLitres: 5000 }], removes: [], replace: true },
        fuelCalibrations: { upserts: [{ id: "c1", storageId: "s1", number: 1, effectiveFrom: "2026-01-02", points: [["0", "0"], ["100", "1000"]] }], removes: [] },
      },
    });
    expect((await db.fuelStorages.toArray()).map((s) => s.code)).toEqual(["T-01"]);
    expect((await db.fuelCalibrations.toArray()).map((c) => c.id)).toEqual(["c1"]);

    await applyChanges(db, { full: false, cursor: "c2", serverTime: "2026-12-09T09:00:00Z", changes: { fuelStorages: { upserts: [], removes: ["s1"] }, fuelCalibrations: { upserts: [], removes: ["c1"] } } });
    expect(await db.fuelStorages.count()).toBe(0);
    expect(await db.fuelCalibrations.count()).toBe(0);
  });
});
