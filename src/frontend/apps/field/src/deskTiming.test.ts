import "fake-indexeddb/auto";
import { openOfflineDb, type DeskTicketRecord } from "@karry/offline";
import { deskTiming, median, noteTicketTime, workClock } from "./deskTiming";

const ticket = (id: string, deskTime?: { ms: number; online: boolean }): DeskTicketRecord => ({
  id, commandId: `c-${id}`, number: { number: 1 }, plate: "RC-2741-B", direction: "outbound", product: "G", customer: null, driver: null,
  first: { kg: "14300", at: "2026-12-03T08:00:00Z" }, second: { kg: "38300", at: "2026-12-03T08:20:00Z" }, netKg: 24000,
  weighmaster: "W", price: null, flags: [], signedAt: "2026-12-03T08:20:00Z", ...(deskTime ? { deskTime } : {}),
});

describe("the desk's clock (P3.5 slice 10, TC-P3-WB-020)", () => {
  it("measures from the first begin to the stop, keeps its first start and starts again after a stop", () => {
    let now = 1_000;
    const clock = workClock(() => now);
    clock.begin();
    now = 5_000;
    clock.begin();
    now = 31_400;
    expect(clock.elapsed()).toBe(30_400);
    expect(clock.stop()).toBe(30_400);
    expect(clock.elapsed()).toBe(0);

    now = 40_000;
    clock.begin();
    now = 41_000;
    expect(clock.stop()).toBe(1_000);
  });

  it("measures nothing when stopped without a start", () => {
    const clock = workClock(() => 9_000);
    expect(clock.stop()).toBe(0);
  });
});

describe("the median of the trucks' times", () => {
  it("takes the middle value, or the mean of the two middle ones", () => {
    expect(median([])).toBeNull();
    expect(median([70])).toBe(70);
    expect(median([95, 60, 80])).toBe(80);
    expect(median([100, 60, 80, 70])).toBe(75);
  });

  it("counts the trucks within 90 s and splits online from offline, leaving out tickets with no time", () => {
    const timing = deskTiming([
      ticket("a", { ms: 60_000, online: true }), ticket("b", { ms: 90_000, online: true }), ticket("c", { ms: 120_400, online: false }), ticket("d"),
    ]);

    expect(timing.all).toEqual({ count: 3, medianSeconds: 90, withinTarget: 2 });
    expect(timing.online).toEqual({ count: 2, medianSeconds: 75, withinTarget: 2 });
    expect(timing.offline).toEqual({ count: 1, medianSeconds: 120, withinTarget: 0 });
  });

  it("has nothing to say when no ticket was measured", () => {
    expect(deskTiming([ticket("a")])).toEqual({ all: null, online: null, offline: null });
  });
});

describe("noting the times on the desk's records", () => {
  it("keeps both passes on the print copy, the rest of the copy untouched", async () => {
    const db = openOfflineDb(`timing-${crypto.randomUUID()}`);
    await db.deskTickets.add(ticket("t1"));

    const noted = await noteTicketTime(db, ticket("t1"), { firstPassMs: 41_000, secondPassMs: 35_000, online: false });

    expect(noted.deskTime).toEqual({ ms: 76_000, online: false });
    expect((await db.deskTickets.get("t1"))?.deskTime).toEqual({ ms: 76_000, online: false });
    expect(noted).toEqual({ ...ticket("t1"), deskTime: { ms: 76_000, online: false } });
  });

  it("counts the second pass alone when the first was not measured", async () => {
    const db = openOfflineDb(`timing-${crypto.randomUUID()}`);
    await db.deskTickets.add(ticket("t2"));

    expect((await noteTicketTime(db, ticket("t2"), { firstPassMs: undefined, secondPassMs: 20_000, online: true })).deskTime).toEqual({ ms: 20_000, online: true });
  });
});
