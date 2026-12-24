import { useEffect, useState } from "react";
import { uuidv7, type KarryOfflineDb } from "@karry/offline";
import { issueCommand, issueRecord, issueRecordType, type IssueTarget } from "./issueRecord";
import type { FormEnvironment } from "./StartShift";
import { signAtStore, type Catalogue, type StoreDraft, type StoreForm } from "./storeDraft";
import { afterLines, storeStock, type Held } from "./storeStock";

/** An issue being typed. */
export interface IssueDraft extends StoreDraft {
  issueId: string;
  target: IssueTarget | null;
  reason: string;
}

export const issueForm: StoreForm<IssueDraft> = {
  name: "partsIssue",
  fresh: () => ({ issueId: uuidv7(), warehouseId: null, target: null, reason: "", lines: [] }),
  idOf: (draft) => draft.issueId,
  isBegun: (draft) => draft.target !== null || draft.lines.length > 0,
};

/** What the chosen store holds, less the tablet's own issues and the lines already typed. */
export function useHeld(db: KarryOfflineDb, issue: { draft: IssueDraft; catalogue: Catalogue }): ReadonlyMap<string, Held> {
  const { draft, catalogue } = issue;
  const [held, setHeld] = useState<ReadonlyMap<string, Held>>(new Map());
  useEffect(() => {
    let active = true;
    if (draft.warehouseId !== null) {
      void storeStock(db, draft.warehouseId).then((found) => {
        if (active) {
          setHeld(found);
        }
      });
    }

    return () => { active = false; };
  }, [db, draft.warehouseId]);
  return afterLines(held, catalogue.items, draft.lines);
}

/** Signs the issue into the outbox for both people and drops its draft; false when there is no record to make or the tablet cannot keep it. */
export async function signIssue(environment: FormEnvironment, draft: IssueDraft, receiverId: string): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { warehouseId, target } = draft;
  if (warehouseId === null || target === null) {
    return false;
  }

  const built = issueRecord({ ...draft, warehouseId, target }, at);
  return "record" in built
    && signAtStore(environment, issueForm.name, { command: issueCommand, recordType: issueRecordType, recordId: draft.issueId, record: { ...built.record }, receiverId }, at);
}
