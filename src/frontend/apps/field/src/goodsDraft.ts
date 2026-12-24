import { useEffect, useState } from "react";
import { uuidv7, type KarryOfflineDb } from "@karry/offline";
import { goodsCommand, goodsRecord, goodsRecordType, signedForHere } from "./goodsRecord";
import type { FormEnvironment } from "./StartShift";
import { signAtStore, type StoreDraft, type StoreForm } from "./storeDraft";

/** A delivery being typed. */
export interface GoodsDraft extends StoreDraft { deliveryId: string; supplier: string; reference: string; note: string }

export const goodsForm: StoreForm<GoodsDraft> = {
  name: "goodsReceiving",
  fresh: () => ({ deliveryId: uuidv7(), warehouseId: null, supplier: "", reference: "", note: "", lines: [] }),
  idOf: (draft) => draft.deliveryId,
  isBegun: ({ supplier, reference, note, lines }) => `${supplier}${reference}${note}`.trim() !== "" || lines.length > 0,
};

/** Signs for the goods into the outbox and drops the draft; false when there is no record to make or the tablet cannot keep it. */
export async function signGoods(environment: FormEnvironment, draft: GoodsDraft): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { warehouseId } = draft;
  if (warehouseId === null) {
    return false;
  }

  const built = goodsRecord({ ...draft, warehouseId }, at);
  return "record" in built
    && signAtStore(environment, goodsForm.name, { command: goodsCommand, recordType: goodsRecordType, recordId: draft.deliveryId, record: { ...built.record }, receiverId: null }, at);
}

/** The items this tablet signed for lately in the store ({@link signedForHere}). */
export function useSignedForHere(db: KarryOfflineDb, warehouseId: string): ReadonlyMap<string, Date> {
  const [signed, setSigned] = useState<ReadonlyMap<string, Date>>(new Map());
  useEffect(() => {
    let active = true;
    void signedForHere(db, warehouseId, new Date()).then((found) => {
      if (active) {
        setSigned(found);
      }
    });
    return () => { active = false; };
  }, [db, warehouseId]);
  return signed;
}
