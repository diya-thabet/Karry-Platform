import "fake-indexeddb/auto";
import { openOfflineDb, plateKey, type TruckRow } from "@karry/offline";
import type { Photo } from "./camera";
import { keepPassOne, maxWeighKg, openTrucks, passOneProblems, weighedKg, type PassOneInput } from "./passOneRules";

const photo: Photo = {
  content: new Uint8Array([1, 2, 3]), contentType: "image/webp", thumbnail: new Uint8Array([1]),
  capture: { sha256: "a".repeat(64), capturedAt: "2026-12-02T08:00:00.000Z", deviceId: "d1", appVersion: "test", width: 1600, height: 900 },
};
const truck: TruckRow = { id: "t1", plate: "123 TU 4567", plateKey: plateKey("123 TU 4567"), status: "active", tareKg: null, tareOn: null, maxPayloadKg: null };
const input = (overrides: Partial<PassOneInput> = {}): PassOneInput => ({
  direction: "outbound", customerId: "c1", productId: "p1", weight: "14 250", photo, driver: "", ...overrides,
});

describe("the first pass (P3.5 slice 4, US-P3-WB-01)", () => {
  it.each([
    ["14250", "14250"], ["14 250", "14250"], [" 9 ", "9"], ["014250", "14250"], [String(maxWeighKg), String(maxWeighKg)],
    ["0", null], ["", null], ["14,250", null], ["14.25", null], ["-5", null], [String(maxWeighKg + 1), null], ["1e4", null], ["1234567", null],
  ])("reads %j as %j kg", (typed, kg) => {
    expect(weighedKg(typed)).toBe(kg);
  });

  it("asks for the product, a weight and the indicator photo; a customer is optional (a walk-in sale)", () => {
    expect(passOneProblems(input())).toEqual([]);
    expect(passOneProblems(input({ customerId: null }))).toEqual([]);
    expect(passOneProblems(input({ productId: null, weight: "abc", photo: null }))).toEqual(["product", "weight", "photo"]);
  });

  it("keeps the first pass with its photo, and never opens the same truck twice", async () => {
    const db = openOfflineDb(`pass-one-${crypto.randomUUID()}`);
    const at = new Date("2026-12-02T08:00:05Z");

    const open = await keepPassOne(db, truck, input({ driver: "  Ali  " }), { userId: "u1", at });

    expect(open).toMatchObject({ truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId: "c1", productId: "p1", driver: "Ali", weighmasterId: "u1" });
    expect(open?.firstPass).toEqual({ kg: "14250", at: "2026-12-02T08:00:05.000Z", photo });
    expect(await keepPassOne(db, truck, input(), { userId: "u1", at })).toBeNull();
    expect(await keepPassOne(db, { ...truck, id: "t2" }, input({ photo: null }), { userId: "u1", at })).toBeNull();
    expect((await openTrucks(db)).map((o) => o.truckId)).toEqual(["t1"]);
    await db.delete();
  });

  it("lists the open trucks oldest first", async () => {
    const db = openOfflineDb(`pass-one-${crypto.randomUUID()}`);
    await keepPassOne(db, { ...truck, id: "late" }, input(), { userId: "u1", at: new Date("2026-12-02T09:00:00Z") });
    await keepPassOne(db, { ...truck, id: "early" }, input(), { userId: "u1", at: new Date("2026-12-02T08:00:00Z") });

    expect((await openTrucks(db)).map((o) => o.truckId)).toEqual(["early", "late"]);
    await db.delete();
  });

  it("keeps the weighmaster's time on the pass when the desk measured it (P3.5 slice 10)", async () => {
    const db = openOfflineDb(`pass-one-${crypto.randomUUID()}`);
    const at = new Date("2026-12-02T08:00:00Z");

    expect((await keepPassOne(db, truck, input(), { userId: "u1", at, firstPassMs: 41_000 }))?.firstPassMs).toBe(41_000);
    expect(await keepPassOne(db, { ...truck, id: "t2" }, input(), { userId: "u1", at })).not.toHaveProperty("firstPassMs");
    await db.delete();
  });
});
