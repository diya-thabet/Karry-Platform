// @vitest-environment node
import "fake-indexeddb/auto";
import { generateDeviceKey, importPinKey, payloadHash, publicJwk } from "@karry/crypto";
import { openOfflineDb, type KarryOfflineDb } from "@karry/offline";
import { closeDayCommand, dailyCloseRecordType, deskDayPath, localDay, namedLines, readDay, signClose, type DailyCloseRecord, type DaySummary } from "./closeDay";

const weighmaster = "0197abcd-1234-7000-8000-0000000000e1";
const deviceId = "0197abcd-1234-7000-8000-0000000000d1";

const summary: DaySummary = {
  day: "2026-12-02", from: "2026-12-01T23:00:00Z", to: "2026-12-02T23:00:00Z", today: "2026-12-03",
  totals: {
    tickets: 3, reversed: 1, netKg: 60_480,
    products: [{ id: "p1", tickets: 3, netKg: 60_480 }],
    customers: [{ id: null, tickets: 1, netKg: 10_000 }, { id: "c1", tickets: 1, netKg: 24_000 }, { id: "c9", tickets: 1, netKg: 26_480 }],
  },
  totalsHash: "sha256:abc", close: null,
};

async function desk(): Promise<KarryOfflineDb> {
  const db = openOfflineDb(`close-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  await db.device.put({
    id: "this", deviceId, tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: 0, role: "weighbridge",
  });
  return db;
}

describe("the daily close at the desk (ADR-0051 §6, TC-P3-WB-022)", () => {
  it("reads the day of the desk's site with a signed request, and nothing when the server cannot be reached", async () => {
    const db = await desk();
    const calls: { url: string; authorization: string | null }[] = [];
    const send = ((url: string, init?: RequestInit) => {
      calls.push({ url, authorization: new Headers(init?.headers).get("Authorization") });
      return Promise.resolve(new Response(JSON.stringify(summary), { status: 200 }));
    }) as typeof fetch;

    expect(await readDay(db, "2026-12-02", send)).toEqual(summary);
    expect(calls).toEqual([{ url: `${deskDayPath}?day=2026-12-02`, authorization: expect.stringMatching(/^Device /) as string }]);
    expect(await readDay(db, "2026-12-02", () => Promise.reject(new TypeError("offline")))).toBeNull();
    expect(await readDay(db, "2026-12-02", () => Promise.resolve(new Response("{}", { status: 400 })))).toBeNull();
  });

  it("signs the totals exactly as the server sent them with their hash, for the weighmaster, and queues the close", async () => {
    const db = await desk();

    const command = await signClose({ db, userId: weighmaster, appVersion: "1.2.3", now: () => new Date("2026-12-03T06:00:00Z") }, summary);

    expect(command).toMatchObject({ type: closeDayCommand, status: "pending" });
    const payload = command.payload as { record: DailyCloseRecord; envelope: Record<string, unknown> };
    expect(payload.record).toEqual({ closeId: expect.any(String) as string, day: "2026-12-02", totals: summary.totals, totalsHash: "sha256:abc" });
    expect(payload.envelope).toMatchObject({
      recordType: dailyCloseRecordType, recordId: payload.record.closeId, payloadHash: await payloadHash(payload.record),
      signer: { userId: weighmaster, role: "weighmaster", deviceId }, context: { deviceTime: "2026-12-03T06:00:00.000Z", appVersion: "1.2.3" },
    });
    expect(await db.outbox.count()).toBe(1);
  });

  it("names the lines from the desk's data: walk-in sales apart, a customer it does not know unnamed", async () => {
    const db = await desk();
    await db.products.put({ id: "p1", code: "G-0/31", name: "Grave 0/31.5", saleUnit: "t", materialId: "m1" });
    await db.customers.put({ id: "c1", code: "CLI-1", legalName: "Bâtisseurs du Cap", basis: "t", blocked: false, blockedReason: null });

    const named = await namedLines(db, summary.totals);

    expect(named.products.map((l) => l.name)).toEqual(["Grave 0/31.5"]);
    expect(named.customers.map((l) => [l.id, l.name])).toEqual([[null, null], ["c1", "Bâtisseurs du Cap"], ["c9", null]]);
  });

  it("takes the day on the desk's own clock", () => {
    expect(localDay(new Date(2026, 0, 5, 23, 59))).toBe("2026-01-05");
  });
});
