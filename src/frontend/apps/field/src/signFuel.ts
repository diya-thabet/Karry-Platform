import { payloadHash, signEnvelope, type SignatureEnvelopeV1 } from "@karry/crypto";
import { enqueue, uuidv7, type DeviceRecord, type KarryOfflineDb, type OutboxRecord } from "@karry/offline";
import type { Photo } from "./camera";

/** Who signs on this tablet: the unlocked attendant (the envelope's signer), and the clock of the moment. */
export interface FuelSigning {
  db: KarryOfflineDb;
  userId: string;
  appVersion: string;
  now?: () => Date;
  /** The role the envelope names for the signer; an attendant by default (a mechanic or an operator signs maintenance records). */
  role?: string;
}

/** The role each signer's envelope names. */
export const attendantRole = "attendant";
export const receiverRole = "receiver";

/** What to sign: the command, the record type its envelope names, the record, the photos it points to and, for a refuel, the receiver. */
export interface FuelToSign {
  command: string;
  recordType: string;
  recordId: string;
  record: Record<string, unknown>;
  photos: readonly Photo[];
  /** The second person who signs the same record on this tablet (ADR-0052); null when the record has one signer. */
  receiverId: string | null;
}

const reference = /^sha256:[0-9a-f]{64}$/;

/** Every `sha256:` reference in a value, at any depth: a report keeps its photos in a list. */
function references(value: unknown): string[] {
  if (typeof value === "string") {
    return reference.test(value) ? [value] : [];
  }

  return value !== null && typeof value === "object" ? Object.values(value).flatMap(references) : [];
}

/** The hashes the record names (`sha256:…`), once each: the evidence an envelope binds. */
export function evidenceOf(record: Record<string, unknown>): `sha256:${string}`[] {
  return [...new Set(references(record))] as `sha256:${string}`[];
}

async function envelopeOf(signing: FuelSigning, device: DeviceRecord, toSign: FuelToSign, signer: { userId: string; role: string }): Promise<SignatureEnvelopeV1> {
  const evidence = evidenceOf(toSign.record);
  return {
    v: 1,
    envelopeId: uuidv7(),
    recordType: toSign.recordType,
    recordId: toSign.recordId,
    recordVersion: 1,
    payloadHash: await payloadHash(toSign.record),
    // An envelope names at least one hash or none at all: a report without a photo has no evidence.
    ...(evidence.length === 0 ? {} : { evidence }),
    signer: { userId: signer.userId, role: signer.role, deviceId: device.deviceId },
    context: { deviceTime: (signing.now ?? (() => new Date()))().toISOString(), appVersion: signing.appVersion },
  };
}

/** The same record signed by the second person on this tablet, as `coSignature` (ADR-0052); the tablet's key signs, the envelope names the person. */
async function coSignature(signing: FuelSigning, device: DeviceRecord, toSign: FuelToSign, receiverId: string) {
  const signed = await signEnvelope(device.privateKey, await envelopeOf(signing, device, toSign, { userId: receiverId, role: receiverRole }));
  return { envelope: signed.envelope, deviceSignature: signed.deviceSignature };
}

/**
 * Signs a fuel record on the tablet (ADR-0046, ADR-0052) and puts it in the outbox with its photos: the attendant's
 * envelope over the record, the receiver's too when there is one, and the capture record of each photo. The server
 * checks the shape again and never refuses a signed fact for a business reason, so run the form's checks first
 * (`dipRecord` and its kin): this signs what it is given.
 */
export async function signFuel(signing: FuelSigning, toSign: FuelToSign): Promise<OutboxRecord> {
  const device = await signing.db.device.get("this");
  if (!device) {
    throw new Error("The tablet is not enrolled.");
  }

  const signed = await signEnvelope(device.privateKey, await envelopeOf(signing, device, toSign, { userId: signing.userId, role: signing.role ?? attendantRole }));
  return enqueue(signing.db, {
    type: toSign.command,
    payload: {
      record: toSign.record, envelope: signed.envelope, deviceSignature: signed.deviceSignature,
      ...(toSign.receiverId === null ? {} : { coSignature: await coSignature(signing, device, toSign, toSign.receiverId) }),
      captures: toSign.photos.map((p) => p.capture),
      clock: { offsetMs: Math.round(device.clockOffsetMs) },
    },
    evidence: toSign.photos.map((p) => ({ content: p.content, contentType: p.contentType, thumbnail: p.thumbnail })),
  });
}
