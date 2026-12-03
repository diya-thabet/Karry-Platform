// @vitest-environment node
import "fake-indexeddb/auto";
import { readFileSync } from "node:fs";
import { generateDeviceKey, importPinKey, payloadHash, publicJwk } from "@karry/crypto";
import { openOfflineDb, type DeskTicketRecord, type KarryOfflineDb } from "@karry/offline";
import { reasonMaxLength, reversalRecord, reversalRecordType, reverseTicketCommand, signReversal } from "./reverseTicket";

interface Vector { name: string; reversalId: string; ticketId: string; reason: string; record: Record<string, unknown> }

const vectors = (JSON.parse(readFileSync(new URL("../../../../../tests/vectors/ticket-reversal-record.json", import.meta.url), "utf8")) as { cases: Vector[] }).cases;

describe("the reversal record the desk signs (tests/vectors/ticket-reversal-record.json)", () => {
  it.each(vectors.map((v) => [v.name, v] as const))("%s", (_, v) => {
    expect(reversalRecord(v.reversalId, v.ticketId, v.reason)).toEqual(v.record);
  });

  it("takes no reason that is empty or longer than the server's", () => {
    expect(reversalRecord("r", "t", "   ")).toBeNull();
    expect(reversalRecord("r", "t", "x".repeat(reasonMaxLength + 1))).toBeNull();
    expect(reversalRecord("r", "t", "x".repeat(reasonMaxLength))).not.toBeNull();
  });
});

const weighmaster = "0197abcd-1234-7000-8000-0000000000e1";
const deviceId = "0197abcd-1234-7000-8000-0000000000d1";
const ticketId = "0197abcd-0000-7000-8000-00000000f001";

const signedTicket = (): DeskTicketRecord => ({
  id: ticketId, commandId: "c-ticket", number: { number: 102 }, plate: "123 TU 4567", direction: "outbound", product: "G-8/16", customer: null,
  driver: null, first: { kg: "14250", at: "2026-12-03T07:12:05Z" }, second: { kg: "38250", at: "2026-12-03T07:41:30Z" }, netKg: 24_000,
  weighmaster: "Sami (W-01)", price: null, flags: [], signedAt: "2026-12-03T07:41:31Z",
});

async function desk(): Promise<KarryOfflineDb> {
  const db = openOfflineDb(`reverse-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  await db.device.put({
    id: "this", deviceId, tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: 0, role: "weighbridge",
  });
  await db.deskTickets.put(signedTicket());
  return db;
}

const signing = (db: KarryOfflineDb) => ({ db, userId: weighmaster, appVersion: "1.2.3", now: () => new Date("2026-12-03T08:00:00Z") });

describe("reversing a ticket at the desk (US-P3-WB-02, ADR-0051 §1)", () => {
  it("signs the reversal for the weighmaster, puts it in the outbox, and notes it on the ticket in the same write", async () => {
    const db = await desk();

    const signed = await signReversal(signing(db), { ticketId, reason: " Wrong product " });

    expect(signed).toMatchObject({ command: { type: reverseTicketCommand } });
    const [command] = await db.outbox.toArray();
    const payload = command?.payload as { record: { reversalId: string; ticketId: string; reason: string }; envelope: Record<string, unknown> & { signer: unknown; context: unknown } };
    expect(payload.record).toEqual({ reversalId: expect.any(String) as string, ticketId, reason: "Wrong product" });
    expect(payload.envelope).toMatchObject({
      recordType: reversalRecordType, recordId: payload.record.reversalId, recordVersion: 1, payloadHash: await payloadHash(payload.record),
      signer: { userId: weighmaster, role: "weighmaster", deviceId }, context: { deviceTime: "2026-12-03T08:00:00.000Z", appVersion: "1.2.3" },
    });
    expect(payload.envelope).not.toHaveProperty("evidence");
    expect((await db.deskTickets.get(ticketId))?.reversal).toEqual({
      id: payload.record.reversalId, commandId: command?.commandId, reason: "Wrong product", signedAt: "2026-12-03T08:00:00.000Z",
    });
  });

  it("reverses a ticket once, never one the desk did not sign, never without a reason", async () => {
    const db = await desk();

    expect(await signReversal(signing(db), { ticketId, reason: "" })).toEqual({ refused: "reason" });
    expect(await signReversal(signing(db), { ticketId: "0197abcd-0000-7000-8000-00000000f999", reason: "Wrong" })).toEqual({ refused: "unknown" });
    await signReversal(signing(db), { ticketId, reason: "Wrong product" });
    expect(await signReversal(signing(db), { ticketId, reason: "Again" })).toEqual({ refused: "reversed" });
    expect(await db.outbox.count()).toBe(1);
  });

  it("reverses a ticket again only once a controller declined its reversal (ADR-0051 §2)", async () => {
    const db = await desk();
    const first = await signReversal(signing(db), { ticketId, reason: "Wrong product" });
    const reversalId = "reversalId" in first ? first.reversalId : "";

    await db.reversals.put({ id: reversalId, ticketId, status: "effective", declineReason: null });
    expect(await signReversal(signing(db), { ticketId, reason: "Again" })).toEqual({ refused: "reversed" });
    await db.reversals.put({ id: reversalId, ticketId, status: "declined", declineReason: "The weights are right" });
    const again = await signReversal(signing(db), { ticketId, reason: "Wrong customer" });

    expect(again).toMatchObject({ command: { type: reverseTicketCommand } });
    expect((await db.deskTickets.get(ticketId))?.reversal?.reason).toBe("Wrong customer");
    expect(await db.outbox.count()).toBe(2);
  });

  it("refuses in the write itself when another tab reversed the ticket meanwhile, and writes nothing", async () => {
    const db = await desk();
    const first = signReversal(signing(db), { ticketId, reason: "Wrong product" });
    const second = signReversal(signing(db), { ticketId, reason: "Wrong customer" });

    const answers = await Promise.all([first, second]);

    expect(answers.filter((a) => "command" in a)).toHaveLength(1);
    expect(answers.filter((a) => "refused" in a)).toEqual([{ refused: "reversed" }]);
    expect(await db.outbox.count()).toBe(1);
  });
});
