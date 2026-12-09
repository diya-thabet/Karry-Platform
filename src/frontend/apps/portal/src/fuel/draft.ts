import { useState } from "react";
import type { Storage, StorageInput } from "./api";
import { typedNumber } from "./format";

export interface StorageDraft {
  siteId: string;
  code: string;
  kind: string;
  product: string;
  name: string;
  capacity: string;
  meterSerial: string;
}

const blank: StorageDraft = { siteId: "", code: "", kind: "tank", product: "diesel", name: "", capacity: "", meterSerial: "" };

const draftOf = (held: Storage): StorageDraft => ({
  siteId: held.siteId,
  code: held.code,
  kind: held.kind,
  product: held.product,
  name: held.name,
  capacity: String(held.capacityLitres),
  meterSerial: held.meterSerial ?? "",
});

export function useStorageDraft(held?: Storage) {
  return useState<StorageDraft>(() => (held ? draftOf(held) : blank));
}

/** What the API is sent for a draft. */
export function storageInput(draft: StorageDraft): StorageInput {
  return {
    siteId: draft.siteId || null,
    code: draft.code,
    kind: draft.kind,
    product: draft.product,
    name: draft.name,
    capacityLitres: typedNumber(draft.capacity),
    meterSerial: draft.meterSerial.trim() || null,
  };
}
