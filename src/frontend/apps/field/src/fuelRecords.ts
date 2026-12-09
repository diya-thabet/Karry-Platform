import { photoReference } from "./camera";

/** The record types the server's strict readers take (Fuel `DipRecord`, `DeliveryRecord`, `DispenseRecord`, `OtherUseRecord`), version 1. */
export const dipRecordType = "fuel.dip";
export const deliveryRecordType = "fuel.delivery";
export const dispenseRecordType = "fuel.dispense";
export const otherUseRecordType = "fuel.other_use";

/** The commands that carry them. */
export const dipCommand = "fuel.dip.record.v1";
export const deliveryCommand = "fuel.delivery.record.v1";
export const dispenseCommand = "fuel.dispense.record.v1";
export const otherUseCommand = "fuel.other_use.record.v1";

/** The limits of the server's readers, as they are (a record outside them is refused for good, and a signed fact is lost). */
export const limits = { maxDipMm: 20_000, maxDeliveryLitres: 1_000_000, minDeliveredLitres: 1, maxDispenseLitres: 50_000, maxReading: 999_999_999, minReason: 10, maxReason: 500 } as const;

export const otherUseKinds = ["generator", "external-vehicle", "sale"] as const;
export type OtherUseKind = (typeof otherUseKinds)[number];

/** A record built, or the first field of the form that cannot be made one (the screen marks it). */
export type Built<R> = { record: R } | { refused: string };

const spaces = /[\s\u00a0\u202f]/g;
const decimalText = /^-?\d{1,9}(\.\d+)?$/;

/**
 * A typed number ("42,5", "5 000", "-3.5") as a whole number of 10^-`scale` units, or undefined when it is not a number
 * with at most `scale` decimals. No float is ever made: the amounts the server reads are exact decimals.
 */
export function decimalUnits(text: string, scale: number): bigint | undefined {
  const typed = text.replace(spaces, "").replace(",", ".");
  if (!decimalText.test(typed)) {
    return undefined;
  }

  const [whole = "", fraction = ""] = typed.split(".");
  return fraction.length > scale ? undefined : BigInt(whole + fraction.padEnd(scale, "0"));
}

/** The exact value of `units` hundredths (or tenths) as the JSON number the record holds: the nearest double, which prints as typed. */
const asNumber = (units: bigint, scale: number): number => Number(units) / 10 ** scale;

/** An amount typed in litres or a reading, to 0.01, between `min` and `max` (inclusive). */
export function amount(text: string, range: { min: number; max: number }): number | undefined {
  const units = decimalUnits(text, 2);
  const value = units === undefined ? undefined : asNumber(units, 2);
  return value !== undefined && value >= range.min && value <= range.max ? value : undefined;
}

/** A dip typed in centimetres to one decimal ("42,5"), as whole millimetres. */
export function dipMm(text: string): number | undefined {
  const units = decimalUnits(text, 1);
  const mm = units === undefined ? undefined : Number(units);
  return mm !== undefined && mm >= 0 && mm <= limits.maxDipMm ? mm : undefined;
}

/** A temperature typed in °C to one decimal, from −30 to 80. */
export function temperature(text: string): number | undefined {
  const units = decimalUnits(text, 1);
  const value = units === undefined ? undefined : asNumber(units, 1);
  return value !== undefined && value >= -30 && value <= 80 ? value : undefined;
}

/** Text of 1 to `max` characters once trimmed, as the record holds it. */
export function text(typed: string, max: number, min = 1): string | undefined {
  const trimmed = typed.trim();
  return trimmed.length >= min && trimmed.length <= max ? trimmed : undefined;
}

/** The parts with none missing (a part that could not be read is `undefined`; `null` is a part left out on purpose). */
type Complete<T> = { [K in keyof T]: Exclude<T[K], undefined> };

function isComplete<T extends object>(parts: T): parts is Complete<T> {
  return Object.values(parts).every((value) => value !== undefined);
}

/** The name of the first part that could not be read: the field of the form the screen marks. */
function firstMissing(parts: object): string {
  return Object.entries(parts).find(([, value]) => value === undefined)?.[0] ?? "";
}

/** The instant as the records write it (UTC, milliseconds). */
const instant = (at: Date): string => at.toISOString();

/** What an attendant types for a dip. */
export interface DipForm { dipId: string; storageId: string; dipCm: string; at: Date; photoSha256: string }

export interface DipRecord { dipId: string; storageId: string; dipMm: number; at: string; photo: string }

export function dipRecord(form: DipForm): Built<DipRecord> {
  const mm = dipMm(form.dipCm);
  return mm === undefined
    ? { refused: "dipCm" }
    : { record: { dipId: form.dipId, storageId: form.storageId, dipMm: mm, at: instant(form.at), photo: photoReference(form.photoSha256) } };
}

/** What is typed for a delivery: the supplier's note, the two dips in cm, the temperature if taken. */
export interface DeliveryForm {
  deliveryId: string; storageId: string; supplier: string; noteNumber: string; orderedLitres: string; deliveredLitres: string;
  dipBeforeCm: string; dipAfterCm: string; temperatureC: string; at: Date; notePhotoSha256: string; meterPhotoSha256: string | null;
}

export interface DeliveryRecord {
  deliveryId: string; storageId: string; supplier: string; noteNumber: string; orderedLitres: number; deliveredLitres: number;
  dipBeforeMm: number; dipAfterMm: number; temperatureC?: number; at: string; notePhoto: string; meterPhoto?: string;
}

export function deliveryRecord(form: DeliveryForm): Built<DeliveryRecord> {
  const parts = {
    supplier: text(form.supplier, 100), noteNumber: text(form.noteNumber, 40),
    orderedLitres: amount(form.orderedLitres, { min: 0, max: limits.maxDeliveryLitres }),
    deliveredLitres: amount(form.deliveredLitres, { min: limits.minDeliveredLitres, max: limits.maxDeliveryLitres }),
    dipBeforeCm: dipMm(form.dipBeforeCm), dipAfterCm: dipMm(form.dipAfterCm),
    temperatureC: form.temperatureC.trim() === "" ? null : temperature(form.temperatureC),
  };
  if (!isComplete(parts)) {
    return { refused: firstMissing(parts) };
  }

  return {
    record: {
      deliveryId: form.deliveryId, storageId: form.storageId, supplier: parts.supplier, noteNumber: parts.noteNumber,
      orderedLitres: parts.orderedLitres, deliveredLitres: parts.deliveredLitres,
      dipBeforeMm: parts.dipBeforeCm, dipAfterMm: parts.dipAfterCm,
      ...(parts.temperatureC === null ? {} : { temperatureC: parts.temperatureC }),
      at: instant(form.at), notePhoto: photoReference(form.notePhotoSha256),
      ...(form.meterPhotoSha256 === null ? {} : { meterPhoto: photoReference(form.meterPhotoSha256) }),
    },
  };
}

/** What is typed for a refuel: the machine, the litres, the dispenser's totalizer and the machine's meter (both or neither). */
export interface DispenseForm {
  dispenseId: string; storageId: string; assetId: string; litres: string; totalizerBefore: string; totalizerAfter: string;
  meter: { meterId: string; reading: string } | null; at: Date; totalizerBeforePhotoSha256: string; totalizerAfterPhotoSha256: string; meterPhotoSha256: string | null;
}

export interface DispenseRecord {
  dispenseId: string; storageId: string; assetId: string; litres: number; totalizerBefore: number; totalizerAfter: number;
  meterId?: string; meterReading?: number; at: string; totalizerBeforePhoto: string; totalizerAfterPhoto: string; meterPhoto?: string;
}

/** The machine's meter and its reading as the record holds them, or undefined when the reading cannot be read. */
function readMeter(meter: { meterId: string; reading: string }, range: { min: number; max: number }): { meterId: string; meterReading: number } | undefined {
  const meterReading = amount(meter.reading, range);
  return meterReading === undefined ? undefined : { meterId: meter.meterId, meterReading };
}

export function dispenseRecord(form: DispenseForm): Built<DispenseRecord> {
  const reading = { min: 0, max: limits.maxReading };
  const parts = {
    litres: amount(form.litres, { min: 0.01, max: limits.maxDispenseLitres }),
    totalizerBefore: amount(form.totalizerBefore, reading), totalizerAfter: amount(form.totalizerAfter, reading),
    meterReading: form.meter === null ? null : readMeter(form.meter, reading),
  };
  if (!isComplete(parts)) {
    return { refused: firstMissing(parts) };
  }

  return {
    record: {
      dispenseId: form.dispenseId, storageId: form.storageId, assetId: form.assetId, litres: parts.litres,
      totalizerBefore: parts.totalizerBefore, totalizerAfter: parts.totalizerAfter,
      ...(parts.meterReading ?? {}),
      at: instant(form.at), totalizerBeforePhoto: photoReference(form.totalizerBeforePhotoSha256), totalizerAfterPhoto: photoReference(form.totalizerAfterPhotoSha256),
      ...(form.meterPhotoSha256 === null ? {} : { meterPhoto: photoReference(form.meterPhotoSha256) }),
    },
  };
}

/** What is typed for fuel given to something that is not a machine: who, how much, why. */
export interface OtherUseForm {
  otherUseId: string; storageId: string; kind: string; counterparty: string; litres: string; reason: string;
  totalizerBefore: string; totalizerAfter: string; at: Date; photoBeforeSha256: string; photoAfterSha256: string;
}

export interface OtherUseRecord {
  otherUseId: string; storageId: string; kind: OtherUseKind; counterparty: string; litres: number; reason: string;
  totalizerBefore: number; totalizerAfter: number; at: string; photoBefore: string; photoAfter: string;
}

export function otherUseRecord(form: OtherUseForm): Built<OtherUseRecord> {
  const reading = { min: 0, max: limits.maxReading };
  const kind = otherUseKinds.find((k) => k === form.kind);
  const parts = {
    kind, counterparty: text(form.counterparty, 100), litres: amount(form.litres, { min: 0.01, max: limits.maxDispenseLitres }),
    reason: text(form.reason, limits.maxReason, limits.minReason),
    totalizerBefore: amount(form.totalizerBefore, reading), totalizerAfter: amount(form.totalizerAfter, reading),
  };
  if (!isComplete(parts)) {
    return { refused: firstMissing(parts) };
  }

  return {
    record: {
      otherUseId: form.otherUseId, storageId: form.storageId, kind: parts.kind, counterparty: parts.counterparty, litres: parts.litres,
      reason: parts.reason, totalizerBefore: parts.totalizerBefore, totalizerAfter: parts.totalizerAfter,
      at: instant(form.at), photoBefore: photoReference(form.photoBeforeSha256), photoAfter: photoReference(form.photoAfterSha256),
    },
  };
}
