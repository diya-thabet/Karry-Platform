// @vitest-environment node
import "fake-indexeddb/auto";
import { generateDeviceKey, importPinKey, publicJwk, verifyEnvelope } from "@karry/crypto";
import { openOfflineDb, sha256Hex, type KarryOfflineDb } from "@karry/offline";
import { describe, expect, it } from "vitest";
import type { Photo } from "./camera";
import { dipCommand, dipRecord, dipRecordType, dispenseCommand, dispenseRecord, dispenseRecordType } from "./fuelRecords";
import { attendantRole, evidenceOf, receiverRole, signFuel } from "./signFuel";

const attendant = "0197abcd-1234-7000-8000-0000000000e1";
const receiver = "0197abcd-1234-7000-8000-0000000000e2";
const deviceId = "0197abcd-1234-7000-8000-0000000000d1";
const storage = "0197abcd-0000-7000-8000-00000000a001";
const at = new Date("2026-12-09T07:15:30.250Z");

async function tablet(): Promise<{ db: KarryOfflineDb; publicKey: CryptoKey }> {
  const db = openOfflineDb(`fuel-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  await db.device.put({
    id: "this", deviceId, tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: -1250.4, role: "field",
  });
  return { db, publicKey: keys.publicKey };
}

async function shot(fill: number): Promise<Photo> {
  const content = new Uint8Array([fill, 2, 3]);
  return {
    content, contentType: "image/webp", thumbnail: new Uint8Array([fill]),
    capture: { sha256: await sha256Hex(content), capturedAt: "2026-12-09T07:15:00.000Z", deviceId, appVersion: "test", width: 1600, height: 900 },
  };
}

interface Signer { userId: string; role: string }
interface Payload {
  record: Record<string, unknown>;
  envelope: { signer: Signer; evidence: string[]; recordType: string };
  deviceSignature: string;
  coSignature?: { envelope: { signer: Signer }; deviceSignature: string };
  captures: { sha256: string }[];
  clock: { offsetMs: number };
}

describe("signing a fuel record on the tablet", () => {
  it("signs a dip once, with its photo as evidence and its capture record", async () => {
    const { db, publicKey } = await tablet();
    const photo = await shot(1);
    const built = dipRecord({ dipId: crypto.randomUUID(), storageId: storage, dipCm: "42,5", at, photoSha256: photo.capture.sha256 });
    if (!("record" in built)) {
      throw new Error("The dip was refused.");
    }

    const command = await signFuel({ db, userId: attendant, appVersion: "1.4.0", now: () => at }, { command: dipCommand, recordType: dipRecordType, recordId: built.record.dipId, record: { ...built.record }, photos: [photo], receiverId: null });

    const payload = command.payload as Payload;
    expect(command.type).toBe("fuel.dip.record.v1");
    expect(payload.envelope).toMatchObject({ recordType: "fuel.dip", signer: { userId: attendant, role: attendantRole, deviceId }, evidence: [`sha256:${photo.capture.sha256}`] });
    expect(payload.coSignature).toBeUndefined();
    expect(payload.captures.map((c) => c.sha256)).toEqual([photo.capture.sha256]);
    expect(payload.clock.offsetMs).toBe(-1250);
    expect(command.blobs).toEqual([photo.capture.sha256]);
    expect(await verifyEnvelope(publicKey, payload.envelope as never, payload.deviceSignature)).toBe(true);
  });

  it("signs a refuel twice: the attendant's envelope, and the receiver's as coSignature over the same record", async () => {
    const { db, publicKey } = await tablet();
    const [before, after] = [await shot(1), await shot(2)];
    const built = dispenseRecord({
      dispenseId: crypto.randomUUID(), storageId: storage, assetId: crypto.randomUUID(), litres: "120,25", totalizerBefore: "5000", totalizerAfter: "5120,25",
      meter: null, at, totalizerBeforePhotoSha256: before.capture.sha256, totalizerAfterPhotoSha256: after.capture.sha256, meterPhotoSha256: null,
    });
    if (!("record" in built)) {
      throw new Error("The refuel was refused.");
    }

    const command = await signFuel({ db, userId: attendant, appVersion: "1.4.0", now: () => at }, { command: dispenseCommand, recordType: dispenseRecordType, recordId: built.record.dispenseId, record: { ...built.record }, photos: [before, after], receiverId: receiver });

    const payload = command.payload as Payload;
    const second = payload.coSignature;
    expect(payload.envelope.signer).toMatchObject({ userId: attendant, role: attendantRole });
    expect(second?.envelope.signer).toMatchObject({ userId: receiver, role: receiverRole });
    expect(await verifyEnvelope(publicKey, payload.envelope as never, payload.deviceSignature)).toBe(true);
    expect(await verifyEnvelope(publicKey, second?.envelope as never, second?.deviceSignature ?? "")).toBe(true);
    expect(payload.envelope.evidence).toHaveLength(2);
    expect(command.blobs).toHaveLength(2);
  });

  it("refuses when the tablet is not enrolled", async () => {
    const db = openOfflineDb(`fuel-${crypto.randomUUID()}`);

    await expect(signFuel({ db, userId: attendant, appVersion: "1" }, { command: dipCommand, recordType: dipRecordType, recordId: "x", record: {}, photos: [], receiverId: null })).rejects.toThrow("not enrolled");
  });

  it("binds each photo once, whichever members name it", () => {
    const hash = `sha256:${"a".repeat(64)}`;

    expect(evidenceOf({ a: hash, b: hash, c: "sha256:short", d: 5, e: `sha256:${"b".repeat(64)}` })).toEqual([hash, `sha256:${"b".repeat(64)}`]);
  });
});
