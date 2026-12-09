import { uuidv7, type FuelStorageRow } from "@karry/offline";
import type { Photo } from "./camera";
import { otherUseCommand, otherUseRecord, otherUseRecordType, type OtherUseForm } from "./fuelRecords";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

/** What the attendant types for fuel that is not for a machine (texts, as typed; `kind` is one of the offered kinds). */
export interface OtherUseFields { kind: string; counterparty: string; litres: string; reason: string; totalizerBefore: string; totalizerAfter: string }

export interface OtherUsePhotos { before: Photo | null; after: Photo | null }

export const emptyOtherUseFields: OtherUseFields = { kind: "", counterparty: "", litres: "", reason: "", totalizerBefore: "", totalizerAfter: "" };

/** The form the builder reads: the photos' hashes are those taken (empty while one is missing). */
export function otherUseFormOf(input: { id: string; storage: FuelStorageRow; fields: OtherUseFields; photos: OtherUsePhotos; at: Date }): OtherUseForm {
  const { photos } = input;
  return {
    ...input.fields, otherUseId: input.id, storageId: input.storage.id, at: input.at,
    photoBeforeSha256: photos.before?.capture.sha256 ?? "", photoAfterSha256: photos.after?.capture.sha256 ?? "",
  };
}

/** Signs the other use into the outbox (one signer; the site manager decides later, ADR-0046); false when no record can be made or the tablet cannot keep it. */
export async function signOtherUse(environment: FormEnvironment, storage: FuelStorageRow, input: { fields: OtherUseFields; photos: OtherUsePhotos }): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { before, after } = input.photos;
  const built = otherUseRecord(otherUseFormOf({ id: uuidv7(), storage, fields: input.fields, photos: input.photos, at }));
  if (!("record" in built)) {
    return false;
  }

  if (before === null || after === null) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at }, {
      command: otherUseCommand, recordType: otherUseRecordType, recordId: built.record.otherUseId, record: { ...built.record }, photos: [before, after], receiverId: null,
    });
    return true;
  } catch {
    return false;
  }
}
