import "fake-indexeddb/auto";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb, type OpenTruckRecord, type OutboxRecord } from "@karry/offline";
import { keepPrintCopy, recentLimit, recentTickets, ticketNumberText, type SignedFacts } from "./deskTickets";
import type { Photo } from "./camera";

const userId = "0197abcd-1234-7000-8000-0000000000e1";
const photo = { sha256: "a".repeat(64) } as unknown as Photo;

const open: OpenTruckRecord = {
  id: "o1", truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId: "c1", productId: "p1", driver: "Ali",
  firstPass: { kg: "14250", at: "2026-12-03T07:00:00.000Z", photo }, weighmasterId: userId,
};
const customer = { id: "c1", code: "CLI-1", legalName: "Bâtisseurs du Cap", basis: "t" as const, blocked: false, blockedReason: null };
const check = { net: 24000, error: null, flags: ["STORED_TARE"] };

const facts = (ticketId: string, signedAt: string): SignedFacts => ({
  ticketId, commandId: `cmd-${ticketId}`, number: { number: 102 }, secondKg: "38250", signedAt: new Date(signedAt), customerSigned: false,
});

async function deskDb(reads: string[]): Promise<KarryOfflineDb> {
  const db = openOfflineDb(`desk-tickets-${crypto.randomUUID()}`);
  await db.device.put({ id: "this", siteId: "s1" } as unknown as DeviceRecord);
  await db.sites.put({ id: "s1", code: "S1", name: "Carrière Nord", type: "quarry", timeZone: "Africa/Tunis" });
  await db.products.put({ id: "p1", code: "G-0/31", name: "Grave 0/31.5", saleUnit: "t", materialId: "m1" });
  await db.prices.put({ id: "v1", customerId: null, currency: "TND", effectiveFrom: "2026-01-01", lines: [{ productId: "p1", unitPrice: "30.5" }] });
  await db.fieldAccess.put({ id: userId, reads });
  return db;
}

const source = (db: KarryOfflineDb) => ({ db, userId, weighmaster: "Sami Trabelsi (PB-1)" });

describe("the desk's print copy (P3.5 slice 7, ADR-0045 §13)", () => {
  it("keeps what the printed ticket shows, frozen at signing", async () => {
    const db = await deskDb([]);

    const copy = await keepPrintCopy(source(db), { open, customer, check }, facts("k1", "2026-12-03T08:00:00.000Z"));

    expect(copy).toEqual({
      id: "k1", commandId: "cmd-k1", number: { number: 102 }, plate: "123 TU 4567", direction: "outbound",
      product: "G-0/31 · Grave 0/31.5", customer: "CLI-1 · Bâtisseurs du Cap", driver: "Ali",
      first: { kg: "14250", at: "2026-12-03T07:00:00.000Z" }, second: { kg: "38250", at: "2026-12-03T08:00:00.000Z" },
      netKg: 24000, weighmaster: "Sami Trabelsi (PB-1)", price: null, flags: ["STORED_TARE"], signedAt: "2026-12-03T08:00:00.000Z", customerSigned: false,
    });
    expect(await db.deskTickets.get("k1")).toEqual(copy);
  });

  it("keeps the price and the amount only for a weighmaster who reads unit prices", async () => {
    const db = await deskDb(["sales.prices.unit-price"]);

    const copy = await keepPrintCopy(source(db), { open, customer, check }, facts("k1", "2026-12-03T08:00:00.000Z"));

    expect(copy.price).toEqual({ unitPrice: "30.5", currency: "TND", saleUnit: "t", amount: "732.000" });
  });

  it("names a product the desk no longer has by its ID, and a ticket without customer as such", async () => {
    const db = await deskDb([]);
    await db.products.clear();

    const copy = await keepPrintCopy(source(db), { open: { ...open, customerId: null }, customer: null, check }, facts("k1", "2026-12-03T08:00:00.000Z"));

    expect([copy.product, copy.customer]).toEqual(["p1", null]);
  });
});

describe("the desk's recent tickets", () => {
  const command = (sequence: number, status: OutboxRecord["status"], code: string | null) =>
    ({ commandId: `cmd-k${String(sequence)}`, sequence, status, code }) as unknown as OutboxRecord;

  it("lists the newest first, each with where its command stands (to send while not in the outbox)", async () => {
    const db = await deskDb([]);
    await keepPrintCopy(source(db), { open, customer, check }, facts("k1", "2026-12-03T08:00:00.000Z"));
    await keepPrintCopy(source(db), { open, customer, check }, facts("k2", "2026-12-03T09:00:00.000Z"));
    await keepPrintCopy(source(db), { open, customer, check }, facts("k3", "2026-12-03T10:00:00.000Z"));
    await db.outbox.bulkPut([command(1, "confirmed", null), command(2, "rejected", "weighbridge.ticket_number_taken")]);

    const rows = await recentTickets(db);

    expect(rows.map((r) => [r.ticket.id, r.status, r.code])).toEqual([
      ["k3", "pending", null], ["k2", "rejected", "weighbridge.ticket_number_taken"], ["k1", "confirmed", null],
    ]);
  });

  it(`keeps the list to the last ${String(recentLimit)}`, async () => {
    const db = await deskDb([]);
    for (let i = 0; i < recentLimit + 2; i++) {
      await keepPrintCopy(source(db), { open, customer, check }, facts(`k${String(i)}`, new Date(Date.UTC(2026, 11, 3, 8, i)).toISOString()));
    }

    const rows = await recentTickets(db);

    expect([rows.length, rows[0]?.ticket.id]).toEqual([recentLimit, `k${String(recentLimit + 1)}`]);
  });

  it("shows a number, or the provisional number until the server gives one", () => {
    expect([ticketNumberText({ number: 102 }), ticketNumberText({ provisionalNumber: "P-0A1B2C3D-4" })]).toEqual(["102", "P-0A1B2C3D-4"]);
  });
});
