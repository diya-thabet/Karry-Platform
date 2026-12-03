import { payloadHash, signEnvelope, type SignatureEnvelopeV1 } from "@karry/crypto";
import { enqueueWith, uuidv7, type DeskTicketRecord, type DeviceRecord, type KarryOfflineDb, type OutboxRecord } from "@karry/offline";
import type { DeskSigning } from "./signTicket";

/** The command a desk sends a signed reversal with (ADR-0051 §1). */
export const reverseTicketCommand = "weighbridge.ticket.reverse.v1";

/** The record type the envelope names (version 1). */
export const reversalRecordType = "weighbridge.ticket_reversal";

/** The longest reason the server takes. */
export const reasonMaxLength = 500;

/** The reversal record, member for member as the server's strict `ReversalRecord` reads it: its ID, the ticket, why. */
export interface ReversalRecord { reversalId: string; ticketId: string; reason: string }

/** A reversal signed and in the outbox, or why not: no reason given, the ticket not on this desk, or reversed already. */
export type SignedReversal = { command: OutboxRecord; reversalId: string } | { refused: "reason" | "unknown" | "reversed" };

/** The reason as the record holds it (spaces around it dropped), or null when it is empty or too long. */
export function reversalReason(text: string): string | null {
  const reason = text.trim();
  return reason.length > 0 && reason.length <= reasonMaxLength ? reason : null;
}

/** The record of a reversal of `ticketId` for this reason, or null when the reason is empty or too long. */
export function reversalRecord(reversalId: string, ticketId: string, reasonText: string): ReversalRecord | null {
  const reason = reversalReason(reasonText);
  return reason === null ? null : { reversalId, ticketId, reason };
}

/** The envelope over the record, for the weighmaster; a reversal has no evidence (ADR-0033). */
async function envelopeOf(signing: DeskSigning, device: DeviceRecord, record: ReversalRecord): Promise<SignatureEnvelopeV1> {
  return {
    v: 1,
    envelopeId: uuidv7(),
    recordType: reversalRecordType,
    recordId: record.reversalId,
    recordVersion: 1,
    payloadHash: await payloadHash(record),
    signer: { userId: signing.userId, role: "weighmaster", deviceId: device.deviceId },
    context: { deviceTime: (signing.now ?? (() => new Date()))().toISOString(), appVersion: signing.appVersion },
  };
}

/**
 * Whether the ticket stands reversed, or waits for a controller: a reversal noted on the desk that a controller has not
 * declined since (a declined reversal leaves the ticket standing, and reversible again; ADR-0051 §2).
 */
async function reversed(db: KarryOfflineDb, ticket: DeskTicketRecord): Promise<boolean> {
  return ticket.reversal !== undefined && (await db.reversals.get(ticket.reversal.id))?.status !== "declined";
}

/** The reversal noted on the ticket's copy with its command, in the command's transaction; refused when the ticket was reversed meanwhile. */
function noting(db: KarryOfflineDb, record: ReversalRecord, signedAt: string) {
  return {
    tables: [db.deskTickets, db.reversals],
    write: async (command: OutboxRecord) => {
      const ticket = await db.deskTickets.get(record.ticketId);
      if (!ticket || (await reversed(db, ticket))) {
        return false;
      }

      await db.deskTickets.put({ ...ticket, reversal: { id: record.reversalId, commandId: command.commandId, reason: record.reason, signedAt } });
      return true;
    },
  };
}

/** Why the ticket may not be reversed here: unknown to this desk, or reversed already (not declined); null when it may. */
async function refusal(db: KarryOfflineDb, ticket: DeskTicketRecord | undefined) {
  if (!ticket) {
    return "unknown" as const;
  }

  return (await reversed(db, ticket)) ? "reversed" as const : null;
}

/**
 * Signs the reversal of a ticket this desk signed (US-P3-WB-02, ADR-0051 §1) and puts it in the outbox, offline as
 * online. The reversal is noted on the ticket's copy in the same IndexedDB transaction, so a ticket is reversed once
 * (again only after a controller declined it).
 * The server stores it pending; a controller countersigns it in the portal.
 */
export async function signReversal(signing: DeskSigning, ask: { ticketId: string; reason: string }): Promise<SignedReversal> {
  const { db } = signing;
  const record = reversalRecord(uuidv7(), ask.ticketId, ask.reason);
  if (record === null) {
    return { refused: "reason" };
  }

  const refused = await refusal(db, await db.deskTickets.get(ask.ticketId));
  if (refused) {
    return { refused };
  }

  const device = await db.device.get("this");
  if (!device) {
    throw new Error("The desk is not enrolled.");
  }

  const signed = await signEnvelope(device.privateKey, await envelopeOf(signing, device, record));
  const command = await enqueueWith(db, {
    type: reverseTicketCommand,
    payload: { record, envelope: signed.envelope, deviceSignature: signed.deviceSignature },
  }, { alongside: noting(db, record, signed.envelope.context.deviceTime) });
  return command ? { command, reversalId: record.reversalId } : { refused: "reversed" };
}
