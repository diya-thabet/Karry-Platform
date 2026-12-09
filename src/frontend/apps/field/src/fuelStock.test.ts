import "fake-indexeddb/auto";
import { openOfflineDb, type KarryOfflineDb } from "@karry/offline";
import { estimateLitres, litresBetween, localDay } from "./fuelStock";

describe("the site's calendar day", () => {
  it("is the date in the site's zone, not in UTC", () => {
    const at = new Date("2026-12-09T23:30:00Z");

    expect(localDay("Africa/Tunis", at)).toBe("2026-12-10");
    expect(localDay("UTC", at)).toBe("2026-12-09");
    expect(localDay("America/New_York", at)).toBe("2026-12-09");
  });
});

describe("the tablet's estimate of a dip", () => {
  let db: KarryOfflineDb;
  beforeEach(async () => {
    db = openOfflineDb(`stock-${crypto.randomUUID()}`);
    await db.fuelCalibrations.bulkPut([
      { id: "old", storageId: "s1", number: 1, effectiveFrom: "2026-01-02", points: [["0", "0"], ["100", "1000"]] },
      { id: "new", storageId: "s1", number: 2, effectiveFrom: "2026-12-10", points: [["0", "0"], ["100", "990"]] },
    ]);
  });

  const input = (at: string, dipMm = 500) => ({ storageId: "s1", timeZone: "Africa/Tunis", dipMm, at: new Date(at) });

  it("reads the table in force on the site's day (a table starting tomorrow in Tunis is already in force at 23:30 UTC)", async () => {
    expect(await estimateLitres(db, input("2026-12-09T12:00:00Z"))).toEqual({ litres: "500.00" });
    expect(await estimateLitres(db, input("2026-12-09T23:30:00Z"))).toEqual({ litres: "495.00" });
  });

  it("says when there is no table yet, or the dip is off it", async () => {
    expect(await estimateLitres(db, { ...input("2026-12-09T12:00:00Z"), storageId: "other" })).toEqual({ none: "no_table" });
    expect(await estimateLitres(db, input("2026-12-09T12:00:00Z", 1001))).toEqual({ none: "out_of_table" });
  });
});

describe("the litres that went in between two dips", () => {
  it.each([["1000.00", "5800.50", "4800.50"], ["0.00", "0.01", "0.01"], ["500.00", "495.25", "-4.75"], ["10.00", "10.00", "0.00"]])("from %s to %s is %s, exactly", (before, after, difference) => {
    expect(litresBetween(before, after)).toBe(difference);
  });
});
