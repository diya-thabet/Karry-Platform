import { useCallback, useEffect, useState } from "react";
import type { KarryOfflineDb, StockItemRow, StoreRow } from "@karry/offline";
import { discardDraft, readDraft, saveDraft } from "./drafts";
import type { IssueLine } from "./issueRecord";
import { signFuel, type FuelToSign } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

const storekeeperRole = "storekeeper";

/** What every form of a store tablet types: the store, and lines of items. */
export interface StoreDraft extends Record<string, unknown> { warehouseId: string | null; lines: IssueLine[] }

/** A form of the store tablet: the name its draft is kept under, and what tells one draft from another. */
export interface StoreForm<D extends StoreDraft> {
  name: string;
  fresh: () => D;
  /** The ID of the record the draft will be. Made once and kept with it, so that it can never reach the server twice. */
  idOf: (draft: D) => string;
  /** Whether there is something on it worth continuing. */
  isBegun: (draft: D) => boolean;
}

/** What the tablet has to offer: the site's stores and the items in use. */
export interface Catalogue { stores: StoreRow[]; items: ReadonlyMap<string, StockItemRow> }

async function catalogueOf(db: KarryOfflineDb): Promise<Catalogue> {
  const [stores, items] = await Promise.all([db.stores.toArray(), db.stockItems.toArray()]);
  return { stores: stores.sort((a, b) => a.name.localeCompare(b.name)), items: new Map(items.map((item) => [item.id, item])) };
}

/** Whether what a draft names is still on the tablet: its store, and the item of each line. */
function stillThere(draft: StoreDraft, { stores, items }: Catalogue): boolean {
  return (draft.warehouseId === null || stores.some((store) => store.id === draft.warehouseId)) && draft.lines.every((line) => items.has(line.itemId));
}

const recordIdOf = (payload: unknown): string | undefined => (payload as { envelope?: { recordId?: string } }).envelope?.recordId;

/** Whether this record was signed already: a draft left by a tablet that stopped just after signing must not be signed again. */
export async function wasSigned(db: KarryOfflineDb, recordId: string): Promise<boolean> {
  return (await db.outbox.filter((command) => recordIdOf(command.payload) === recordId).count()) > 0;
}

/** The draft this storekeeper left, unless it was signed just before the tablet stopped. */
async function unsigned<D extends StoreDraft>(db: KarryOfflineDb, userId: string, form: StoreForm<D>, now: Date): Promise<D | null> {
  const left = await readDraft<D>(db, userId, form.name, now);
  return left === null || (await wasSigned(db, form.idOf(left))) ? null : left;
}

/** Whether this storekeeper left the form with something on it unsigned. */
export async function leftUnsigned<D extends StoreDraft>(db: KarryOfflineDb, userId: string, form: StoreForm<D>, now: Date): Promise<boolean> {
  const left = await unsigned(db, userId, form, now);
  return left !== null && form.isBegun(left);
}

const clockOf = (environment: FormEnvironment): Date => (environment.now ?? (() => new Date()))();

/** The draft this storekeeper left unsigned, or a new one; the only store of a site is chosen already. */
async function opened<D extends StoreDraft>(environment: FormEnvironment, form: StoreForm<D>, catalogue: Catalogue): Promise<D> {
  const left = await unsigned(environment.db, environment.session.userId, form, clockOf(environment));
  if (left !== null && stillThere(left, catalogue)) {
    return left;
  }

  const only = catalogue.stores.length === 1 ? catalogue.stores[0] : undefined;
  return { ...form.fresh(), warehouseId: only?.id ?? null };
}

/** What is being typed in a form of the store tablet, kept as a draft at every change; null until it is read. */
export function useStoreDraft<D extends StoreDraft>(environment: FormEnvironment, form: StoreForm<D>) {
  const { db, session } = environment;
  const [state, setState] = useState<{ catalogue: Catalogue; draft: D } | null>(null);
  useEffect(() => {
    let active = true;
    void catalogueOf(db).then(async (catalogue) => {
      const draft = await opened(environment, form, catalogue);
      if (active) {
        setState({ catalogue, draft });
      }
    });
    return () => { active = false; };
    // Read once: the environment is rebuilt at every render of the home, the tablet and the person are not.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [db, session.userId, form]);

  const set = (next: Partial<D>) => {
    if (state !== null) {
      const draft = { ...state.draft, ...next };
      setState({ ...state, draft });
      void saveDraft(db, { operatorId: session.userId, form: form.name }, draft, clockOf(environment));
    }
  };
  const discard = useCallback(() => discardDraft(db, session.userId, form.name), [db, session.userId, form]);
  return { state, set, discard };
}

/** Signs the record into the outbox as the storekeeper, and the receiver when there is one, and drops the draft; false when the tablet cannot keep it. */
export async function signAtStore(environment: FormEnvironment, formName: string, toSign: Omit<FuelToSign, "photos">, at: Date): Promise<boolean> {
  const { db, session, appVersion } = environment;
  try {
    await signFuel({ db, userId: session.userId, appVersion, now: () => at, role: storekeeperRole }, { ...toSign, photos: [] });
  } catch {
    return false;
  }

  // Signed and kept: a draft that could not be dropped is recognised by its ID the next time.
  await discardDraft(db, session.userId, formName).catch(() => undefined);
  return true;
}
