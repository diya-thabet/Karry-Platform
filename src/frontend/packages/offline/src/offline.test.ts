import "fake-indexeddb/auto";
import { Dexie } from "dexie";
import { generateDeviceKey, importPinKey, publicJwk, sign, verify } from "@karry/crypto";
import { applyChanges, assetByLabel, lastRefresh, openOfflineDb, plateKey, searchAssets, searchTrucks, userByEmployeeId, words, type AssetRow, type ChangeSet, type KarryOfflineDb, type TruckRow } from "./index";

const site = "0192f0c1-0000-7000-8000-000000005001";
const asset = (n: number, overrides: Partial<AssetRow> = {}): AssetRow => ({
  id: `0192f0c1-0000-7000-8000-${String(n).padStart(12, "0")}`, code: `PEL-${String(n).padStart(2, "0")}`, name: `Pelle Caterpillar 336 n°${String(n)}`,
  type: "excavator", siteId: site, status: "active", make: "Caterpillar", model: "336", serialNumber: `CAT${String(n)}`, plate: null, labelCode: `KRY1:L${String(n)}`,
  ...overrides,
});
const user = (n: number, employeeId = `OP-${String(n)}`) => ({ id: `0192f0c1-0000-7000-8000-${String(900000 + n).padStart(12, "0")}`, employeeId, name: `Opérateur ${String(n)}`, pin: null });

const allCollections = (overrides: Partial<ChangeSet["changes"]> = {}): ChangeSet["changes"] => ({
  sites: { upserts: [{ id: site, code: "CAR-NORD", name: "Carrière Nord", type: "quarry", timeZone: "Africa/Tunis" }], removes: [] },
  shiftPatterns: { upserts: [], removes: [] }, assets: { upserts: [], removes: [] }, meters: { upserts: [], removes: [] },
  materials: { upserts: [], removes: [] }, users: { upserts: [], removes: [] }, meterStates: { upserts: [], removes: [] }, nonWorkingDays: { upserts: [], removes: [] },
  checklistTemplates: { upserts: [], removes: [], replace: true }, safetyHolds: { upserts: [], removes: [], replace: true }, reviewOutcomes: { upserts: [], removes: [], replace: true }, notices: { upserts: [], removes: [], replace: true },
  fuelStorages: { upserts: [], removes: [], replace: true }, fuelCalibrations: { upserts: [], removes: [] }, lastRefuels: { upserts: [], removes: [] }, workOrders: { upserts: [], removes: [] },
  ...overrides,
});

let db: KarryOfflineDb;
let n = 0;
beforeEach(() => { db = openOfflineDb(`test-${String(++n)}`); });
afterEach(async () => { await db.delete(); });

describe("device record (ADR-0028 §2, TC-P1-OFF-008)", () => {
  it("keeps the non-extractable keys across reopening the database, still able to sign", async () => {
    const { privateKey, publicKey } = await generateDeviceKey();
    const pinKey = await importPinKey(new Uint8Array(32).fill(3));
    await db.device.put({ id: "this", deviceId: "d1", tenantId: "t1", siteId: site, privateKey, publicKey: await publicJwk(publicKey), pinKey, enrolledAt: "2026-10-28T10:00:00Z", clockOffsetMs: 0 });
    db.close();

    const reopened = openOfflineDb(db.name);
    const device = await reopened.device.get("this");
    if (!device) throw new Error("device record lost");
    expect(device.privateKey.extractable).toBe(false);
    expect(await verify(publicKey, "x", await sign(device.privateKey, "x") as Uint8Array<ArrayBuffer>)).toBe(true);
    reopened.close();
  });
});

describe("reference data (US-P1-OFF-03 AC1/AC2)", () => {
  it("a full snapshot replaces each collection and records the refresh time", async () => {
    await db.assets.put({ ...asset(99), words: ["old"] });
    expect(await lastRefresh(db)).toBeNull();

    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z", changes: allCollections({ assets: { upserts: [asset(1), asset(2)], removes: [] } }) });

    expect((await db.assets.toArray()).map((a) => a.code)).toEqual(["PEL-01", "PEL-02"]);
    expect(await lastRefresh(db)).toBe("2026-10-28T10:00:00Z");
    expect((await db.syncState.get("assets"))?.lastFullAt).toBe("2026-10-28T10:00:00Z");
  });

  it("a delta adds, replaces and removes rows (a machine moved away, an operator deactivated) and keeps the last full time", async () => {
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z", changes: allCollections({ assets: { upserts: [asset(1), asset(2)], removes: [] }, users: { upserts: [user(1), user(2)], removes: [] } }) });

    await applyChanges(db, {
      full: false, cursor: "c2", serverTime: "2026-10-28T10:05:00Z",
      changes: { assets: { upserts: [asset(1, { name: "Pelle renommée" }), asset(3)], removes: [asset(2).id] }, users: { upserts: [], removes: [user(2).id] } },
    });

    expect((await db.assets.toArray()).map((a) => `${a.code} ${a.name}`)).toEqual(["PEL-01 Pelle renommée", "PEL-03 Pelle Caterpillar 336 n°3"]);
    expect((await db.users.toArray()).map((u) => u.employeeId)).toEqual(["OP-1"]);
    expect(await db.syncState.get("assets")).toEqual({ collection: "assets", cursor: "c2", lastSuccessAt: "2026-10-28T10:05:00Z", lastFullAt: "2026-10-28T10:00:00Z" });
  });

  it("a collection marked replace is replaced whole even in a delta (a deleted shift pattern version)", async () => {
    const version = (id: string, effectiveFrom: string) => ({ id, siteId: site, effectiveFrom, shifts: [{ code: "J", name: "Jour", start: "06:00", end: "18:00", days: ["mon", "tue"] }] });
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z", changes: allCollections({ shiftPatterns: { upserts: [version("p1", "2026-01-01"), version("p2", "2027-01-01")], removes: [], replace: true }, assets: { upserts: [asset(1)], removes: [] } }) });

    await applyChanges(db, { full: false, cursor: "c2", serverTime: "2026-10-28T10:05:00Z", changes: { shiftPatterns: { upserts: [version("p1", "2026-01-01")], removes: [], replace: true }, assets: { upserts: [asset(2)], removes: [] } } });

    expect((await db.shiftPatterns.toArray()).map((p) => p.id)).toEqual(["p1"]);
    expect(await db.assets.count()).toBe(2);
  });

  it("applies the same delta twice without change (the cursor overlap)", async () => {
    const delta: ChangeSet = { full: false, cursor: "c2", serverTime: "2026-10-28T10:05:00Z", changes: { assets: { upserts: [asset(1)], removes: [asset(7).id] } } };
    await applyChanges(db, delta);
    await applyChanges(db, delta);

    expect(await db.assets.count()).toBe(1);
  });

  it("keeps nothing of an answer that fails half-way, cursor included", async () => {
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z", changes: allCollections({ assets: { upserts: [asset(1)], removes: [] } }) });
    const broken = { id: undefined } as unknown as ReturnType<typeof user>;

    await expect(applyChanges(db, { full: true, cursor: "c9", serverTime: "2026-10-28T11:00:00Z", changes: allCollections({ assets: { upserts: [asset(5)], removes: [] }, users: { upserts: [broken], removes: [] } }) })).rejects.toThrow();

    expect((await db.assets.toArray()).map((a) => a.code)).toEqual(["PEL-01"]);
    expect((await db.syncState.get("assets"))?.cursor).toBe("c1");
  });

  it("keeps where each meter stands, and drops a meter whose machine left the site (P2.5)", async () => {
    const meter = (n: number) => `0192f0c1-0000-7000-8000-${String(700000 + n).padStart(12, "0")}`;
    const ended = { id: meter(1), lastEnd: { entryId: "e1", value: "104.0", at: "2026-11-09T10:00:00Z" }, open: null };
    const running = {
      id: meter(2), lastEnd: null,
      open: { entryId: "e2", version: 1, operatorId: "u1", startedAt: "2026-11-09T06:00:00Z", startValue: "7.0", shiftDate: "2026-11-09", shiftCode: "M" },
    };
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-11-09T10:00:00Z", changes: allCollections({ meterStates: { upserts: [ended, running], removes: [] } }) });

    await applyChanges(db, { full: false, cursor: "c2", serverTime: "2026-11-09T10:05:00Z", changes: { meterStates: { upserts: [], removes: [meter(2)] } } });

    expect(await db.meterStates.toArray()).toEqual([ended]);
  });
});

describe("checklists and holds (P2.6)", () => {
  it("keeps the newest checklist per machine type and drops a released hold at the next pull", async () => {
    const template = { id: "t2", assetType: "excavator", version: 2, required: true, items: [{ code: "brakes", texts: { fr: "Freins" }, critical: true, photoOnNotOk: true }] };
    const hold = { id: "h1", assetId: "a1", items: ["brakes"], openedAt: "2026-11-09T06:00:00Z" };
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-11-09T10:00:00Z", changes: allCollections({ checklistTemplates: { upserts: [template], removes: [], replace: true }, safetyHolds: { upserts: [hold], removes: [], replace: true } }) });
    expect(await db.safetyHolds.where("assetId").equals("a1").count()).toBe(1);

    await applyChanges(db, { full: false, cursor: "c2", serverTime: "2026-11-09T10:05:00Z", changes: { checklistTemplates: { upserts: [template], removes: [], replace: true }, safetyHolds: { upserts: [], removes: [], replace: true } } });

    expect(await db.checklistTemplates.where("assetType").equals("excavator").first()).toEqual(template);
    expect(await db.safetyHolds.count()).toBe(0);
  });
});

describe("schema upgrade (P2.5 to P4.7: schemas v3 to v18)", () => {
  it("opens a v2 database with its outbox and blobs intact and the new tables empty", async () => {
    const name = `upgrade-${String(++n)}`;
    const v2 = new Dexie(name);
    v2.version(1).stores({ device: "id", settings: "id", sites: "id, code", shiftPatterns: "id, siteId", assets: "id, code, labelCode, siteId, *words", meters: "id, assetId", materials: "id, code", users: "id, &employeeId", syncState: "collection", unlocks: "userId", outbox: "commandId, &sequence, status" });
    v2.version(2).stores({ outbox: "commandId, &sequence, status", blobs: "sha256, purgeAfter" });
    await v2.table("outbox").put({ commandId: "c1", sequence: 1, status: "pending" });
    await v2.table("blobs").put({ sha256: "ab", purgeAfter: null });
    v2.close();

    const upgraded = openOfflineDb(name);

    expect(await upgraded.outbox.count()).toBe(1);
    expect(await upgraded.blobs.count()).toBe(1);
    expect(await upgraded.meterStates.count()).toBe(0);
    expect(await upgraded.nonWorkingDays.count()).toBe(0);
    expect(await upgraded.drafts.count()).toBe(0);
    expect(await upgraded.checklistTemplates.count()).toBe(0);
    expect(await upgraded.safetyHolds.count()).toBe(0);
    expect(await upgraded.reviewOutcomes.count()).toBe(0);
    expect(await upgraded.notices.count()).toBe(0);
    expect(await upgraded.noticeReads.count()).toBe(0);
    for (const table of [upgraded.trucks, upgraded.customers, upgraded.products, upgraded.prices, upgraded.openTrucks, upgraded.fieldAccess, upgraded.numbering, upgraded.deskTickets, upgraded.reversals, upgraded.orders, upgraded.workOrders, upgraded.fuelStorages, upgraded.fuelCalibrations, upgraded.lastRefuels, upgraded.stores, upgraded.stockItems, upgraded.stock]) {
      expect(await table.count()).toBe(0);
    }
    expect(upgraded.verno).toBe(19);
    await upgraded.delete();
  });
});

const truck = (id: string, plate: string): TruckRow => ({ id, plate, plateKey: plateKey(plate), status: "active", tareKg: "14250", tareOn: "2026-11-30", maxPayloadKg: "26000" });

describe("weighbridge desk data (P3.5, ADR-0045 §5)", () => {
  it("keeps the desk's collections, prices whole at each pull, and the refresh time still reads the field collections", async () => {
    const price = (id: string, effectiveFrom: string) => ({ id, customerId: null, currency: "TND", effectiveFrom, lines: [{ productId: "p1", unitPrice: "30.5" }] });
    await applyChanges(db, {
      full: true, cursor: "c1", serverTime: "2026-12-02T10:00:00Z",
      changes: allCollections({
        trucks: { upserts: [truck("t1", "123 TU 4567")], removes: [] },
        customers: { upserts: [{ id: "c1", code: "CLI-1", legalName: "Bâtisseurs", basis: "t", blocked: true, blockedReason: "Impayés" }], removes: [] },
        products: { upserts: [{ id: "p1", code: "G-0/31", name: "Grave", saleUnit: "t", materialId: "m1" }], removes: [] },
        prices: { upserts: [price("l1", "2026-12-01"), price("l2", "2026-12-05")], removes: [], replace: true },
      }),
    });
    expect(await lastRefresh(db)).toBe("2026-12-02T10:00:00Z");

    await applyChanges(db, {
      full: false, cursor: "c2", serverTime: "2026-12-02T10:05:00Z",
      changes: { trucks: { upserts: [], removes: ["t1"] }, prices: { upserts: [price("l2", "2026-12-05")], removes: [], replace: true } },
    });

    expect(await db.trucks.count()).toBe(0);
    expect((await db.prices.toArray()).map((p) => p.id)).toEqual(["l2"]);
    expect((await db.customers.get("c1"))?.blocked).toBe(true);
  });

  it("a field tablet that never gets the desk's collections still has a refresh time", async () => {
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-12-02T10:00:00Z", changes: allCollections() });

    expect(await lastRefresh(db)).toBe("2026-12-02T10:00:00Z");
  });

  it("finds a truck by any part of its plate however it is typed, plates starting with it first", async () => {
    await db.trucks.bulkPut([truck("t1", "123 TU 4567"), truck("t2", "45 TU 1234"), truck("t3", "200 TU 9")]);

    expect((await searchTrucks(db, "45")).map((t) => t.id)).toEqual(["t2", "t1"]);
    expect((await searchTrucks(db, "tu-456")).map((t) => t.id)).toEqual(["t1"]);
    expect(await searchTrucks(db, " - ")).toEqual([]);
    expect(plateKey("123 tü-4567")).toBe("123TU4567");
  });
});

describe("offline search (US-P1-OFF-03 AC3, US-P1-OFF-04)", () => {
  beforeEach(async () => {
    await applyChanges(db, {
      full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z",
      changes: allCollections({
        assets: { upserts: [asset(1), asset(2, { code: "CHG-01", name: "Chargeuse Volvo", make: "Volvo", model: "L150H", plate: "152 TU 3245", labelCode: "KRY1:CHG" }), asset(3, { code: "CON-01", name: "Concasseur à mâchoires", make: "Metso" })], removes: [] },
        users: { upserts: [user(1, "OP-7")], removes: [] },
      }),
    });
  });

  it("finds machines by word prefixes, accents and case ignored", async () => {
    expect((await searchAssets(db, "pel 33")).map((a) => a.code)).toEqual(["PEL-01"]);
    expect((await searchAssets(db, "MACHOIRE")).map((a) => a.code)).toEqual(["CON-01"]);
    expect((await searchAssets(db, "152 tu")).map((a) => a.code)).toEqual(["CHG-01"]);
    expect((await searchAssets(db, "chg-01")).map((a) => a.code)).toEqual(["CHG-01"]);
    expect(await searchAssets(db, "grue")).toEqual([]);
    expect((await searchAssets(db, "  ")).map((a) => a.code)).toEqual(["CHG-01", "CON-01", "PEL-01"]);
  });

  it("selects a machine by its QR label code and a user by employee ID as typed", async () => {
    expect((await assetByLabel(db, " KRY1:CHG "))?.code).toBe("CHG-01");
    expect(await assetByLabel(db, "KRY1:NOPE")).toBeUndefined();
    expect((await userByEmployeeId(db, " op-7 "))?.name).toBe("Opérateur 1");
  });

  it("normalizes words", () => {
    expect(words("Pelle CAT-336 n°3, Évaporé")).toEqual(["pelle", "cat", "336", "n", "3", "evapore"]);
  });
});

describe("volume (TC-P1-OFF-004 early warning; the reference-device run is in the field app suite)", () => {
  it("stores 2,000 machines and 500 users and searches them quickly", async () => {
    const assets = Array.from({ length: 2000 }, (_, i) => asset(i + 1, { code: `M-${String(i + 1).padStart(4, "0")}`, name: `${["Pelle", "Chargeuse", "Tombereau", "Foreuse"][i % 4] ?? ""} ${String(i)}` }));
    const users = Array.from({ length: 500 }, (_, i) => user(i + 1));
    await applyChanges(db, { full: true, cursor: "c1", serverTime: "2026-10-28T10:00:00Z", changes: allCollections({ assets: { upserts: assets, removes: [] }, users: { upserts: users, removes: [] } }) });

    const started = performance.now();
    const found = await searchAssets(db, "tomb 19");
    const operator = await userByEmployeeId(db, "OP-499");
    const elapsed = performance.now() - started;

    expect(found.length).toBeGreaterThan(0);
    expect(operator?.employeeId).toBe("OP-499");
    expect(elapsed).toBeLessThan(500);
  });
});
