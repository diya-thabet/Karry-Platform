// @vitest-environment node
import "fake-indexeddb/auto";
import { readFileSync } from "node:fs";
import { generateDeviceKey, importPinKey, payloadHash, publicJwk } from "@karry/crypto";
import { openOfflineDb, sha256Hex, type DeskNumberingRecord, type KarryOfflineDb, type OpenTruckRecord } from "@karry/offline";
import type { Photo } from "./camera";
import type { TicketNumber } from "./numberingRules";
import { issueTicketCommand, signTicket, ticketRecord, ticketRecordType, type TicketToSign } from "./signTicket";

interface Vector {
  name: string;
  open: Omit<OpenTruckRecord, "id" | "plate" | "weighmasterId" | "firstPass"> & { firstPass: { kg: string; at: string; photoSha256: string } };
  second: { kg: string; at: string; photoSha256: string };
  number: TicketNumber;
  override: { by: string; reason: string } | null;
  customerSignatureSha256: string | null;
  corrects?: { ticketId: string; reversalId: string };
  record: Record<string, unknown> & { ticketId: string };
}

const vectors = (JSON.parse(readFileSync(new URL("../../../../../tests/vectors/scale-ticket-record.json", import.meta.url), "utf8")) as { cases: Vector[] }).cases;

const photo = (sha256: string, fill = 1): Photo => ({
  content: new Uint8Array([fill, 2, 3]), contentType: "image/webp", thumbnail: new Uint8Array([fill]),
  capture: { sha256, capturedAt: "2026-12-03T07:00:00.000Z", deviceId: "d1", appVersion: "test", width: 1600, height: 900 },
});

const toSign = (v: Vector): TicketToSign => ({
  open: { ...v.open, id: "o1", plate: "123 TU 4567", weighmasterId: "u1", firstPass: { kg: v.open.firstPass.kg, at: v.open.firstPass.at, photo: photo(v.open.firstPass.photoSha256) } },
  second: { kg: v.second.kg, at: new Date(v.second.at), photo: photo(v.second.photoSha256, 9) },
  override: v.override,
  customerSignature: v.customerSignatureSha256 === null ? null : { png: new Uint8Array([137, 80, 78, 71]), sha256: v.customerSignatureSha256 },
  ...(v.corrects ? { corrects: v.corrects } : {}),
});

describe("the ticket record the desk signs (tests/vectors/scale-ticket-record.json)", () => {
  it.each(vectors.map((v) => [v.name, v] as const))("%s", (_, v) => {
    expect(ticketRecord(v.record.ticketId, toSign(v), v.number)).toEqual(v.record);
  });
});

function firstCase(): Vector {
  const found = vectors[0];
  if (!found) {
    throw new Error("scale-ticket-record.json has no case.");
  }

  return found;
}

const weighmaster = "0197abcd-1234-7000-8000-0000000000e1";
const deviceId = "0197abcd-1234-7000-8000-0000000000d1";

async function desk(numbering: Partial<DeskNumberingRecord>): Promise<{ db: KarryOfflineDb; input: TicketToSign }> {
  const db = openOfflineDb(`sign-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  await db.device.put({
    id: "this", deviceId, tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: -1250.4, role: "weighbridge",
  });
  await db.numbering.put({
    id: "this", policy: "online_only", storedTareAllowed: false, blocks: [{ id: "b1", first: 101, last: 150, next: 102 }], provisionalNext: 1,
    refreshedAt: "2026-12-03T06:00:00Z", ...numbering,
  });
  const input = { ...toSign(firstCase()), customerSignature: null };
  await db.openTrucks.put(input.open);
  return { db, input };
}

const signing = (db: KarryOfflineDb) => ({ db, userId: weighmaster, appVersion: "1.2.3", now: () => new Date("2026-12-03T07:41:31Z") });

describe("signing a ticket at the desk (ADR-0044 §3, ADR-0045 §12)", () => {
  it("signs the record with the next number, both photos as evidence, and closes the open truck in the same write", async () => {
    const { db, input } = await desk({});

    const signed = await signTicket(signing(db), input);

    expect(signed).toMatchObject({ number: { number: 102 } });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe(issueTicketCommand);
    const payload = command?.payload as { record: { ticketId: string; number: number }; envelope: Record<string, unknown>; captures: unknown[]; clock: unknown; evidence: unknown[] };
    expect(payload.record.number).toBe(102);
    expect(payload.envelope).toMatchObject({
      recordType: ticketRecordType, recordId: payload.record.ticketId, recordVersion: 1, payloadHash: await payloadHash(payload.record),
      evidence: [`sha256:${"1".repeat(64)}`, `sha256:${"2".repeat(64)}`], signer: { userId: weighmaster, role: "weighmaster", deviceId },
      context: { deviceTime: "2026-12-03T07:41:31.000Z", appVersion: "1.2.3" },
    });
    expect([payload.captures.length, payload.evidence.length, payload.clock]).toEqual([2, 2, { offsetMs: -1250 }]);
    expect(await db.openTrucks.count()).toBe(0);
    expect((await db.numbering.get("this"))?.blocks[0]?.next).toBe(103);
  });

  it("names the customer's signature in the record and the envelope, and sends its PNG as evidence (§14)", async () => {
    const { db, input } = await desk({});
    const png = new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]);
    const sha256 = await sha256Hex(png);

    await signTicket(signing(db), { ...input, customerSignature: { png, sha256 } });

    const [command] = await db.outbox.toArray();
    const payload = command?.payload as { record: { customerSignature: string }; envelope: { evidence: string[] }; evidence: { sha256: string; contentType: string }[] };
    expect(payload.record.customerSignature).toBe(`sha256:${sha256}`);
    expect(payload.envelope.evidence).toEqual([`sha256:${"1".repeat(64)}`, `sha256:${"2".repeat(64)}`, `sha256:${sha256}`]);
    expect(payload.evidence.at(-1)).toMatchObject({ sha256, contentType: "image/png" });
  });

  it("signs with a provisional number where the company allows it and no number is left", async () => {
    const { db, input } = await desk({ policy: "provisional_allowed", blocks: [], provisionalNext: 4 });

    expect(await signTicket(signing(db), input)).toMatchObject({ number: { provisionalNumber: "P-0197ABCD-4" } });
    expect((await db.numbering.get("this"))?.provisionalNext).toBe(5);
  });

  it("refuses to sign with no number left under online_only, and keeps the truck open", async () => {
    const { db, input } = await desk({ blocks: [{ id: "b1", first: 101, last: 101, next: 102 }] });

    expect(await signTicket(signing(db), input)).toEqual({ refused: "no_number" });
    expect([await db.outbox.count(), await db.openTrucks.count()]).toEqual([0, 1]);
  });

  it("signs a truck's ticket once: a second signing finds it closed and gives no number", async () => {
    const { db, input } = await desk({});
    await signTicket(signing(db), input);

    expect(await signTicket(signing(db), input)).toEqual({ refused: "closed" });
    expect(await db.outbox.count()).toBe(1);
    expect((await db.numbering.get("this"))?.blocks[0]?.next).toBe(103);
  });
});
