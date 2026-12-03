import { payloadHash, signEnvelope, type SignatureEnvelopeV1 } from "@karry/crypto";
import { enqueueWith, uuidv7, type DeviceRecord, type KarryOfflineDb, type OpenTruckRecord, type OutboxRecord } from "@karry/offline";
import { photoReference, type Photo } from "./camera";
import { nextNumber, takeNumber, type TicketNumber } from "./numberingRules";

/** The command a desk sends a signed ticket with (ADR-0044 §3). */
export const issueTicketCommand = "weighbridge.ticket.issue.v1";

/** The record type the envelope names: a ticket is version 1, never changed, only reversed. */
export const ticketRecordType = "weighbridge.scale_ticket";

/** A pass as the record holds it: whole kg, when, how it was read, and the indicator photo's hash. */
export interface PassRecord { kg: number; at: string; source: "manual" | "stored_tare"; photo?: string }

/**
 * The ticket record, member for member as the server's strict `TicketRecord` reads it (no other member): its ID, its
 * number (final or provisional), the direction, the parties, both passes, a blocked customer's override and the hash of
 * the customer's or driver's signature, and what a corrected ticket replaces. The price is not in it: the server freezes the price list's at issue.
 */
export type TicketRecord = TicketNumber & {
  ticketId: string;
  direction: OpenTruckRecord["direction"];
  truckId: string;
  driver?: string;
  customerId?: string;
  productId: string;
  firstPass: PassRecord;
  secondPass: PassRecord;
  override?: { by: string; reason: string };
  customerSignature?: string;
  corrects?: TicketCorrection;
};

/** What a corrected ticket replaces (ADR-0051 §3): the original ticket and its effective reversal. */
export interface TicketCorrection { ticketId: string; reversalId: string }

/** The customer's or driver's handwritten signature (ADR-0045 §14): its PNG and the PNG's SHA-256 (hex). */
export interface CustomerSignature { png: Uint8Array; sha256: string }

/**
 * What the weighmaster signs: the open truck, its second pass, an override of a blocked customer, the signature
 * the customer or driver gave before (optional), and the ticket it corrects after an effective reversal (optional).
 */
export interface TicketToSign {
  open: OpenTruckRecord;
  second: { kg: string; at: Date; photo: Photo };
  override: { by: string; reason: string } | null;
  customerSignature: CustomerSignature | null;
  corrects?: TicketCorrection;
}

/** Who signs, on which desk: the unlocked weighmaster (the envelope's signer). */
export interface DeskSigning {
  db: KarryOfflineDb;
  userId: string;
  appVersion: string;
  now?: () => Date;
}

/** A ticket signed and in the outbox, or why not: no number left, or the truck's ticket was signed already. */
export type SignedTicket = { command: OutboxRecord; ticketId: string; number: TicketNumber } | { refused: "no_number" | "closed" };

const firstPhotoOf = (open: OpenTruckRecord) => open.firstPass.photo as Photo;

/** The record of a ticket with this number. */
export function ticketRecord(ticketId: string, input: TicketToSign, number: TicketNumber): TicketRecord {
  const { open, second, override, customerSignature, corrects } = input;
  return {
    ticketId, ...number, direction: open.direction, truckId: open.truckId,
    ...(open.driver === null ? {} : { driver: open.driver }),
    ...(open.customerId === null ? {} : { customerId: open.customerId }),
    productId: open.productId,
    firstPass: { kg: Number(open.firstPass.kg), at: open.firstPass.at, source: "manual", photo: photoReference(firstPhotoOf(open).capture.sha256) },
    secondPass: { kg: Number(second.kg), at: second.at.toISOString(), source: "manual", photo: photoReference(second.photo.capture.sha256) },
    ...(override === null ? {} : { override: { by: override.by.trim(), reason: override.reason.trim() } }),
    ...(customerSignature === null ? {} : { customerSignature: photoReference(customerSignature.sha256) }),
    ...(corrects ? { corrects: { ticketId: corrects.ticketId, reversalId: corrects.reversalId } } : {}),
  };
}

/** The envelope binding the record with both indicator photos and the customer's signature, for the weighmaster (ADR-0033). */
async function envelopeOf(signing: DeskSigning, device: DeviceRecord, record: TicketRecord): Promise<SignatureEnvelopeV1> {
  return {
    v: 1,
    envelopeId: uuidv7(),
    recordType: ticketRecordType,
    recordId: record.ticketId,
    recordVersion: 1,
    payloadHash: await payloadHash(record),
    // Each photo once: the envelope names a piece of evidence once, as the outbox stores it once.
    evidence: [...new Set([record.firstPass.photo, record.secondPass.photo, record.customerSignature].filter((hash) => hash !== undefined))] as `sha256:${string}`[],
    signer: { userId: signing.userId, role: "weighmaster", deviceId: device.deviceId },
    context: { deviceTime: (signing.now ?? (() => new Date()))().toISOString(), appVersion: signing.appVersion },
  };
}

/** The number taken and the open truck closed, both or neither, in the transaction that keeps the command. */
function closing(db: KarryOfflineDb, device: DeviceRecord, input: TicketToSign, number: TicketNumber) {
  return {
    tables: [db.numbering, db.openTrucks],
    write: async () => {
      if (!(await db.openTrucks.get(input.open.id)) || !(await takeNumber(db, device.deviceId, number))) {
        return false;
      }

      await db.openTrucks.delete(input.open.id);
      return true;
    },
  };
}

/** One try: the record with the desk's next number, signed and enqueued; null when the number or the truck changed meanwhile. */
async function trySign(signing: DeskSigning, device: DeviceRecord, ticket: { id: string; input: TicketToSign; number: TicketNumber }): Promise<OutboxRecord | null> {
  const { db } = signing;
  const record = ticketRecord(ticket.id, ticket.input, ticket.number);
  const signed = await signEnvelope(device.privateKey, await envelopeOf(signing, device, record));
  const photos = [firstPhotoOf(ticket.input.open), ticket.input.second.photo];
  const signature = ticket.input.customerSignature;
  const evidence = photos.map((p) => ({ content: p.content, contentType: p.contentType, thumbnail: p.thumbnail }));
  return enqueueWith(db, {
    type: issueTicketCommand,
    payload: {
      record, envelope: signed.envelope, deviceSignature: signed.deviceSignature, captures: photos.map((p) => p.capture),
      clock: { offsetMs: Math.round(device.clockOffsetMs) },
    },
    evidence: signature === null ? evidence : [...evidence, { content: signature.png, contentType: "image/png" as const }],
  }, { alongside: closing(db, device, ticket.input, ticket.number) });
}

/**
 * Signs a ticket at the second pass (US-P3-WB-01, ADR-0044 §3, ADR-0045 §12) and puts it in the outbox with both
 * indicator photos: the desk's next number (a block's, or a provisional one) is taken, and the open truck closed, in the
 * same IndexedDB transaction as the command, so no number is ever given without its ticket. Run the rules first
 * (`passTwoResult`): this signs what it is given.
 */
export async function signTicket(signing: DeskSigning, input: TicketToSign): Promise<SignedTicket> {
  const { db } = signing;
  const device = await db.device.get("this");
  if (!device) {
    throw new Error("The desk is not enrolled.");
  }

  const ticketId = uuidv7();
  for (;;) {
    const number = nextNumber(await db.numbering.get("this"), device.deviceId);
    if (number === null) {
      return { refused: "no_number" };
    }

    const command = await trySign(signing, device, { id: ticketId, input, number });
    if (command) {
      return { command, ticketId, number };
    }

    if (!(await db.openTrucks.get(input.open.id))) {
      return { refused: "closed" };
    }
  }
}
