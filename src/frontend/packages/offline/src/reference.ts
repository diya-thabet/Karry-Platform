import {
  collections, deskCollections, storeCollections, type StoreRow, type StockItemRow, type StockRow, type AssetRow, type ChecklistTemplateRow, type Collection, type FieldUserRow, type KarryOfflineDb, type MaterialRow, type MeterRow, type MeterStateRow,
  type NonWorkingDayRow, type NoticeRow, type ReviewOutcomeRow, type SafetyHoldRow, type ShiftPatternRow, type SiteRow, type StoredAsset, type TruckRow, type CustomerRow, type ProductRow, type PriceRow, type FieldAccessRow, type ReversalRow, type OrderRow, type FuelStorageRow, type FuelCalibrationRow, type LastRefuelRow, type WorkOrderRow,
} from "./schema";
import { words } from "./search";

interface Rows {
  sites: SiteRow;
  shiftPatterns: ShiftPatternRow;
  assets: AssetRow;
  meters: MeterRow;
  materials: MaterialRow;
  users: FieldUserRow;
  meterStates: MeterStateRow;
  nonWorkingDays: NonWorkingDayRow;
  checklistTemplates: ChecklistTemplateRow;
  safetyHolds: SafetyHoldRow;
  reviewOutcomes: ReviewOutcomeRow;
  notices: NoticeRow;
  trucks: TruckRow;
  customers: CustomerRow;
  products: ProductRow;
  prices: PriceRow;
  fieldAccess: FieldAccessRow;
  reversals: ReversalRow;
  orders: OrderRow;
  fuelStorages: FuelStorageRow;
  fuelCalibrations: FuelCalibrationRow;
  lastRefuels: LastRefuelRow;
  workOrders: WorkOrderRow;
  stores: StoreRow;
  stockItems: StockItemRow;
  stock: StockRow;
}

/** One answer of `GET /api/v1/sync/changes` (ADR-0028 §5): rows to keep, IDs to drop, and where to continue. */
export interface ChangeSet {
  /** A full snapshot replaces each collection it names; a delta only adds, replaces and removes rows. */
  full: boolean;
  cursor: string;
  serverTime: string;
  /** `replace`: the rows are the whole collection (small ones, such as the site's shift patterns), even in a delta. */
  changes: { [C in Collection]?: { upserts: Rows[C][]; removes: string[]; replace?: boolean } };
}

function stored(asset: AssetRow): StoredAsset {
  const text = [asset.code, asset.name, asset.make, asset.model, asset.serialNumber, asset.plate].filter(Boolean).join(" ");
  return { ...asset, words: [...new Set(words(text))] };
}

/**
 * Applies a change set in one IndexedDB transaction: either the whole answer is kept with its cursor, or nothing is
 * (a tablet that loses power mid-write pulls the same changes again). Rows are applied idempotently, so the 5-minute
 * overlap of the cursor is harmless.
 */
export async function applyChanges(db: KarryOfflineDb, set: ChangeSet): Promise<void> {
  const all = [...collections, ...deskCollections, ...storeCollections];
  await db.transaction("rw", [...all.map((c) => db.table(c)), db.syncState], async () => {
    for (const collection of all) {
      const change = set.changes[collection];
      if (!change) {
        continue;
      }

      const table = db.table(collection);
      if (set.full || change.replace === true) {
        await table.clear();
      }

      const upserts = collection === "assets" ? (change.upserts as AssetRow[]).map(stored) : change.upserts;
      await table.bulkPut(upserts);
      await table.bulkDelete(change.removes);
      const previous = await db.syncState.get(collection);
      await db.syncState.put({
        collection,
        cursor: set.cursor,
        lastSuccessAt: set.serverTime,
        lastFullAt: set.full ? set.serverTime : (previous?.lastFullAt ?? null),
      });
    }
  });
}

/** When the reference data was last refreshed (shown on the home screen), or null before the first download. */
export async function lastRefresh(db: KarryOfflineDb): Promise<string | null> {
  // The field collections: a desk gets them too, a field tablet never gets the desk's.
  const states = (await db.syncState.toArray()).filter((s) => (collections as readonly string[]).includes(s.collection));
  const times = states.map((s) => s.lastSuccessAt).filter((t): t is string => t !== null).sort();
  return times.length === collections.length ? (times[0] ?? null) : null;
}
