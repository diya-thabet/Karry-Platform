import { payloadHash, signEnvelope, type SignatureEnvelopeV1 } from "@karry/crypto";
import { enqueue, uuidv7, type DeviceRecord, type KarryOfflineDb, type OutboxRecord } from "@karry/offline";
import type { DeskSigning } from "./signTicket";
import { deviceFetch } from "./sync";

/** The desk's site's day on the server (ADR-0051 §6): the site comes from the signed request, never the query. */
export const deskDayPath = "/api/v1/weighbridge/desk/day";

/** The command a desk sends a signed close with. */
export const closeDayCommand = "weighbridge.day.close.v1";

/** The record type the envelope names (version 1). */
export const dailyCloseRecordType = "weighbridge.daily_close";

/** One line of a day's totals: a product or a customer (null: walk-in sales), its tickets and their net in whole kg. */
export interface TotalLine { id: string | null; tickets: number; netKg: number }

/** A site's day as the server counts it; effectively reversed tickets apart. */
export interface DayTotals { tickets: number; reversed: number; netKg: number; products: TotalLine[]; customers: TotalLine[] }

/** A day's close: who signed it and when, and the totals it signed. */
export interface DayClose { id: string; closedAt: string; weighmaster: string; totals: DayTotals; totalsHash: string }

/** The server's answer for a day: its instants, the site's today, the totals and their hash, its close once closed. */
export interface DaySummary { day: string; from: string; to: string; today: string; totals: DayTotals; totalsHash: string; close: DayClose | null }

/** The close record, member for member as the server's strict `DailyCloseRecord` reads it. */
export interface DailyCloseRecord { closeId: string; day: string; totals: DayTotals; totalsHash: string }

/** A day on the desk's clock as `yyyy-MM-dd`. */
export function localDay(now: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${String(now.getFullYear())}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

/** Reads a day of the desk's site; null when the desk is not enrolled, offline, or the server refused. */
export async function readDay(db: KarryOfflineDb, day: string, send: typeof fetch = fetch): Promise<DaySummary | null> {
  const device = await db.device.get("this");
  if (!device) {
    return null;
  }

  try {
    const response = await deviceFetch(db, device, "GET", `${deskDayPath}?day=${encodeURIComponent(day)}`, send);
    return response.ok ? ((await response.json()) as DaySummary) : null;
  } catch {
    return null;
  }
}

/** The close of the day read: the totals exactly as the server sent them, so they hash to what it counted. */
export function closeRecord(closeId: string, summary: DaySummary): DailyCloseRecord {
  return { closeId, day: summary.day, totals: summary.totals, totalsHash: summary.totalsHash };
}

/** The envelope over the record, for the weighmaster; a close has no evidence. */
async function envelopeOf(signing: DeskSigning, device: DeviceRecord, record: DailyCloseRecord): Promise<SignatureEnvelopeV1> {
  return {
    v: 1,
    envelopeId: uuidv7(),
    recordType: dailyCloseRecordType,
    recordId: record.closeId,
    recordVersion: 1,
    payloadHash: await payloadHash(record),
    signer: { userId: signing.userId, role: "weighmaster", deviceId: device.deviceId },
    context: { deviceTime: (signing.now ?? (() => new Date()))().toISOString(), appVersion: signing.appVersion },
  };
}

/**
 * Signs the close of a day the desk read (TC-P3-WB-022) and puts it in the outbox, which sends a command as soon as it
 * joins (`whenQueued`): the server stores it only while the totals are still its own. A close that could not leave now
 * leaves with the next sync, and the server says then whether the totals still stand.
 */
export async function signClose(signing: DeskSigning, summary: DaySummary): Promise<OutboxRecord> {
  const { db } = signing;
  const device = await db.device.get("this");
  if (!device) {
    throw new Error("The desk is not enrolled.");
  }

  const record = closeRecord(uuidv7(), summary);
  const signed = await signEnvelope(device.privateKey, await envelopeOf(signing, device, record));
  return enqueue(db, { type: closeDayCommand, payload: { record, envelope: signed.envelope, deviceSignature: signed.deviceSignature } });
}

/** A line of the totals with what the desk calls it: the product's or customer's name, null for walk-in sales or one the desk does not know. */
export interface NamedLine extends TotalLine { name: string | null }

/** The totals' lines named from the desk's reference data, so the weighmaster reads what they sign. */
export async function namedLines(db: KarryOfflineDb, totals: DayTotals): Promise<{ products: NamedLine[]; customers: NamedLine[] }> {
  const products = await db.products.bulkGet(totals.products.map((line) => line.id ?? ""));
  const customers = await db.customers.bulkGet(totals.customers.map((line) => line.id ?? ""));
  return {
    products: totals.products.map((line, i) => ({ ...line, name: products[i]?.name ?? null })),
    customers: totals.customers.map((line, i) => ({ ...line, name: line.id === null ? null : customers[i]?.legalName ?? null })),
  };
}
