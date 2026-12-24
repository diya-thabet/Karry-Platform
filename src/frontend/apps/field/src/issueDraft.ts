import { useCallback, useEffect, useState } from "react";
import { uuidv7, type KarryOfflineDb, type StockItemRow, type StoreRow } from "@karry/offline";
import { discardDraft, readDraft, saveDraft } from "./drafts";
import { issueCommand, issueRecord, issueRecordType, type IssueLine, type IssueTarget } from "./issueRecord";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";
import { afterLines, storeStock, wasSigned, type Held } from "./storeStock";

/** The name of the form's draft, and the role its first envelope names. */
export const partsIssueForm = "partsIssue";
const storekeeperRole = "storekeeper";

/** An issue being typed. Its ID is made once and kept with the draft, so that it can never reach the stock twice. */
export interface IssueDraft extends Record<string, unknown> {
  issueId: string;
  warehouseId: string | null;
  target: IssueTarget | null;
  reason: string;
  lines: IssueLine[];
}

export const newIssue = (): IssueDraft => ({ issueId: uuidv7(), warehouseId: null, target: null, reason: "", lines: [] });

/** What the tablet has to offer: the site's stores and the items in use. */
export interface Catalogue { stores: StoreRow[]; items: ReadonlyMap<string, StockItemRow> }

async function catalogueOf(db: KarryOfflineDb): Promise<Catalogue> {
  const [stores, items] = await Promise.all([db.stores.toArray(), db.stockItems.toArray()]);
  return { stores: stores.sort((a, b) => a.name.localeCompare(b.name)), items: new Map(items.map((item) => [item.id, item])) };
}

/** Whether what a draft names is still on the tablet: its store, and the item of each line. */
function stillThere(draft: IssueDraft, { stores, items }: Catalogue): boolean {
  return (draft.warehouseId === null || stores.some((store) => store.id === draft.warehouseId)) && draft.lines.every((line) => items.has(line.itemId));
}

/** The draft this storekeeper left, unless it was signed just before the tablet stopped. */
async function unsigned(db: KarryOfflineDb, userId: string, now: Date): Promise<IssueDraft | null> {
  const left = await readDraft<IssueDraft>(db, userId, partsIssueForm, now);
  return left === null || (await wasSigned(db, left.issueId)) ? null : left;
}

/** Whether this storekeeper left an issue with something on it unsigned. */
export async function leftUnsigned(db: KarryOfflineDb, userId: string, now: Date): Promise<boolean> {
  const left = await unsigned(db, userId, now);
  return left !== null && (left.target !== null || left.lines.length > 0);
}

/** The issue this storekeeper left unsigned, or a new one; the only store of a site is chosen already. */
async function opened(environment: FormEnvironment, catalogue: Catalogue): Promise<IssueDraft> {
  const { db, session, now = () => new Date() } = environment;
  const left = await unsigned(db, session.userId, now());
  if (left !== null && stillThere(left, catalogue)) {
    return left;
  }

  const only = catalogue.stores.length === 1 ? catalogue.stores[0] : undefined;
  return { ...newIssue(), warehouseId: only?.id ?? null };
}

/** The issue being typed, kept as a draft at every change; null until it is read. */
export function useIssue(environment: FormEnvironment) {
  const { db, session } = environment;
  const [state, setState] = useState<{ catalogue: Catalogue; draft: IssueDraft } | null>(null);
  useEffect(() => {
    let active = true;
    void catalogueOf(db).then(async (catalogue) => {
      const draft = await opened(environment, catalogue);
      if (active) {
        setState({ catalogue, draft });
      }
    });
    return () => { active = false; };
    // Read once: the environment is rebuilt at every render of the home, the tablet and the person are not.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [db, session.userId]);

  const set = (next: Partial<IssueDraft>) => {
    if (state !== null) {
      const draft = { ...state.draft, ...next };
      setState({ ...state, draft });
      void saveDraft(db, session.userId, partsIssueForm, draft, (environment.now ?? (() => new Date()))());
    }
  };
  const discard = useCallback(() => discardDraft(db, session.userId, partsIssueForm), [db, session.userId]);
  return { state, set, discard };
}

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
  if (!("record" in built)) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at, role: storekeeperRole }, {
      command: issueCommand, recordType: issueRecordType, recordId: draft.issueId, record: { ...built.record }, photos: [], receiverId,
    });
  } catch {
    return false;
  }

  // Signed and kept: a draft that could not be dropped is recognised by its ID the next time.
  await discardDraft(environment.db, environment.session.userId, partsIssueForm).catch(() => undefined);
  return true;
}
