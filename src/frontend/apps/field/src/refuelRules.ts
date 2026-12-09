import { uuidv7, type FuelStorageRow, type MeterRow, type StoredAsset } from "@karry/offline";
import type { Photo } from "./camera";
import { amount, decimalUnits, dispenseCommand, dispenseRecord, dispenseRecordType, limits, type DispenseForm } from "./fuelRecords";
import { litresBetween } from "./fuelStock";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

/** What the attendant types for a refuel (texts, as typed). */
export interface DispenseFields { litres: string; totalizerBefore: string; totalizerAfter: string; meterReading: string }

export interface DispensePhotos { before: Photo | null; after: Photo | null; meter: Photo | null }

export const emptyDispenseFields: DispenseFields = { litres: "", totalizerBefore: "", totalizerAfter: "", meterReading: "" };

/** What a refuel is about: the storage, the machine and its meter (null when it has none). */
export interface DispenseTarget { storage: FuelStorageRow; machine: StoredAsset; meter: MeterRow | null }

/** The form the builder reads: the meter is part of it when a reading was typed. */
export function dispenseFormOf(input: { id: string; target: DispenseTarget; fields: DispenseFields; photos: DispensePhotos; at: Date }): DispenseForm {
  const { target, fields, photos } = input;
  const typedReading = fields.meterReading.trim() !== "";
  return {
    dispenseId: input.id, storageId: target.storage.id, assetId: target.machine.id, litres: fields.litres,
    totalizerBefore: fields.totalizerBefore, totalizerAfter: fields.totalizerAfter,
    meter: target.meter !== null && typedReading ? { meterId: target.meter.id, reading: fields.meterReading } : null,
    at: input.at, totalizerBeforePhotoSha256: photos.before?.capture.sha256 ?? "", totalizerAfterPhotoSha256: photos.after?.capture.sha256 ?? "",
    meterPhotoSha256: photos.meter?.capture.sha256 ?? null,
  };
}

/** The photos that go with the record: both totalizer photos, and the meter's when one was taken. */
const photosOf = (photos: { before: Photo; after: Photo; meter: Photo | null }): Photo[] => (photos.meter === null ? [photos.before, photos.after] : [photos.before, photos.after, photos.meter]);

/**
 * Signs the refuel into the outbox: the attendant's signature and, as `coSignature`, the receiver's (ADR-0052). False when
 * no record can be made from the form (the button waits for it) or the tablet cannot keep it.
 */
export async function signDispense(environment: FormEnvironment, input: { target: DispenseTarget; fields: DispenseFields; photos: DispensePhotos; receiverId: string }): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { before, after, meter } = input.photos;
  const built = dispenseRecord(dispenseFormOf({ id: uuidv7(), target: input.target, fields: input.fields, photos: input.photos, at }));
  if (!("record" in built)) {
    return false;
  }

  if (before === null || after === null) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at }, {
      command: dispenseCommand, recordType: dispenseRecordType, recordId: built.record.dispenseId, record: { ...built.record },
      photos: photosOf({ before, after, meter }), receiverId: input.receiverId,
    });
    return true;
  } catch {
    return false;
  }
}

/** A machine's tank may take this much more than its size before a refuel is flagged (the server's `DispenseRules.TankTolerance`). */
const tankTolerance = 1.05;

/** Whether the litres typed are more than the machine's tank takes; false while there is no tank size or no valid litres. */
export function exceedsTank(typedLitres: string, tankLitres: number | null | undefined): boolean {
  const litres = amount(typedLitres, { min: 0.01, max: limits.maxDispenseLitres });
  if (litres === undefined) {
    return false;
  }

  return typeof tankLitres === "number" && litres > tankLitres * tankTolerance;
}

/** The litres the totalizer readings differ by when that is not the litres typed; null when they agree or something is not typed yet. */
export function readingsGap(fields: DispenseFields): string | null {
  const [before, after] = [decimalUnits(fields.totalizerBefore, 2), decimalUnits(fields.totalizerAfter, 2)];
  if (before === undefined || after === undefined) {
    return null;
  }

  const litres = decimalUnits(fields.litres, 2);
  if (litres === undefined) {
    return null;
  }

  return after - before === litres ? null : litresBetween(fields.totalizerBefore, fields.totalizerAfter);
}
