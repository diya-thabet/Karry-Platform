import { Dexie, type EntityTable } from "dexie";
import type { DevicePublicKey, PinVerifier } from "@karry/crypto";

/** This tablet once enrolled (one row, id "this"); the keys are CryptoKeys the browser never exports (ADR-0028 §2). */
export interface DeviceRecord {
  id: "this";
  deviceId: string;
  tenantId: string;
  siteId: string;
  privateKey: CryptoKey;
  publicKey: DevicePublicKey;
  pinKey: CryptoKey;
  enrolledAt: string;
  /** Server clock minus device clock, in milliseconds, measured at each successful exchange. */
  clockOffsetMs: number;
  /** The last sequence number given to a command (schema v2); absent before the first command. */
  lastSequence?: number;
  /** What the device is for, chosen at enrollment (ADR-0045 §4): absent on a device enrolled before P3.5, a field tablet. */
  role?: DeviceRole;
}

/** `field`: shifts and checklists; `weighbridge`: the weighbridge desk (ADR-0045); `store`: the store tablet (ADR-0059). */
export type DeviceRole = "field" | "weighbridge" | "store";

/** What the server says about how this tablet behaves (US-P1-OFF-04 AC2/AC3). */
export interface SettingsRecord {
  id: "this";
  autoLockMinutes: number;
  offlineSessionHours: number;
}

export interface SiteRow { id: string; code: string; name: string; type: string; timeZone: string }
/** A shift of a pattern version: wall-clock times "HH:mm" (an end before the start ends the next day), days "mon".."sun". */
export interface ShiftRow { code: string; name: string; start: string; end: string; days: string[] }
export interface ShiftPatternRow { id: string; siteId: string; effectiveFrom: string; shifts: ShiftRow[] }
/** A day the site does not work (P2.5): no shift starts on it. `date` is the site's local date "YYYY-MM-DD". */
export interface NonWorkingDayRow { id: string; siteId: string; date: string; name: string }
export interface AssetRow {
  id: string; code: string; name: string; type: string; siteId: string; status: string;
  make: string | null; model: string | null; serialNumber: string | null; plate: string | null;
  /** The code printed on the machine's QR label, null before a label exists. */
  labelCode: string | null;
  /** What the machine's own fuel tank holds, in litres (450.5), null when unknown (P3.9: a refuel above it is flagged). */
  fuelTankLitres?: number | null;
}
/** A tank or bowser of the site (P3.9, Fuel `fuelStorages`): lower-case `kind` (`tank`, `bowser`) and `product` (`diesel`, `petrol`, `adblue`). Active ones only. */
export interface FuelStorageRow { id: string; code: string; kind: string; product: string; name: string; capacityLitres: number }
/** A storage's calibration table (P3.9, Fuel `fuelCalibrations`): points as `[dipCm, litres]` strings, so decimals are exact. */
export interface FuelCalibrationRow { id: string; storageId: string; number: number; effectiveFrom: string; points: [string, string][] }
/** `office`: the meter's last reading typed in the office (W-8), absent on rows pulled before it was sent. */
export interface MeterRow { id: string; assetId: string; kind: string; unit: string; status: string; office?: { value: string; at: string } }
export interface MaterialRow { id: string; code: string; name: string; kind: string }
export interface FieldUserRow { id: string; employeeId: string; name: string; pin: PinVerifier | null }
/** A machine's latest refuel on the site (P3.9, Fuel `lastRefuels`), `id` the machine's; amounts are decimal texts. */
export interface LastRefuelRow { id: string; at: string; litres: string; meterId: string | null; meterReading: string | null }

/** A store of the tablet's site that issues parts, with its bins in use (P5.4, Inventory `stores`), whole at every pull. */
export interface StoreRow { id: string; name: string; kind: string; bins: { id: string; code: string; name: string | null }[] }
/** An item in use (P5.4, Inventory `stockItems`): `tracking` is `none`, `lot` or `serial`; a pack's quantity is in `unit`, as decimal text. */
export interface StockItemRow { id: string; code: string; name: string; unit: string; tracking: string; packs: { name: string; quantity: string }[] }
/** What a store holds of an item (P5.4, Inventory `stock`), as decimal text; never a cost. It may be of a store not in `stores` (archived). */
export interface StockRow {
  id: string; warehouseId: string; itemId: string; quantity: string;
  lots: { lot: string; quantity: string }[];
  serials: { serial: string; binId: string | null }[];
  placed: { binId: string; lot: string | null; quantity: string }[];
}

/** A checklist line of a work order, with its done mark. */
export interface WorkTaskRow { title: string; done: boolean }

/**
 * A work order of the tablet's site that is scheduled or in progress, or on a store tablet one that takes parts (P4.7, Maintenance `workOrders`): what to do, where,
 * when and for whom (`plannedFor` are user IDs). Never a cost or a rate.
 */
export interface WorkOrderRow {
  id: string;
  number: string;
  assetId: string;
  assetCode: string;
  type: string;
  priority: string;
  status: string;
  description: string;
  machineStopped: boolean;
  tasks: WorkTaskRow[];
  plannedStart?: string | null;
  plannedEnd?: string | null;
  plannedFor: string[];
}

/**
 * Where a meter stands (P2.5, FieldOps `meterStates`): the end of its last ended segment, the reference a start is
 * checked against, and its last segment while that one still runs. Values as the records write them ("12482.5").
 */
export interface MeterStateRow {
  id: string;
  lastEnd: { entryId: string; value: string; at: string } | null;
  open: { entryId: string; version: number; operatorId: string; startedAt: string; startValue: string; shiftDate: string | null; shiftCode: string | null } | null;
}

/** An item of a checklist (ADR-0035 §2): its text per language, whether a Not OK stops the machine, whether it needs a photo. */
export interface ChecklistItemRow { code: string; texts: Record<string, string>; critical: boolean; photoOnNotOk: boolean }
/** The newest published checklist of a machine type (P2.6, FieldOps `checklistTemplates`); `required`: answered before every start. */
export interface ChecklistTemplateRow { id: string; assetType: string; version: number; required: boolean; items: ChecklistItemRow[] }
/** An open safety hold (P2.6, FieldOps `safetyHolds`): no start on the machine until a manager releases it. */
export interface SafetyHoldRow { id: string; assetId: string; items: string[]; openedAt: string }

/**
 * A controller's decision on one of the site's shift entries (P2.8, Verification `reviewOutcomes`, ADR-0037 §8):
 * `approved` or `rejected`, with the reason code and comment of a rejection. The site's last 14 days, whole at each pull.
 */
export interface ReviewOutcomeRow { id: string; recordId: string; recordVersion: number; status: string; reasonCode: string | null; comment: string | null }

/**
 * A notice for someone who works on this site's tablets (P2.10, Notifications `notices`, ADR-0039 §3): a rejected
 * entry, for whom, with the values its words name. The site's last 14 days, whole at each pull; the tablet shows each
 * person only theirs.
 */
export interface NoticeRow { id: string; recipientId: string; type: string; parameters: Record<string, string>; createdAt: string }

/** A notice its person marked read on this tablet (kept on the tablet only: the tablet pulls as a device). */
export interface NoticeReadRecord { id: string; readAt: string }

/** An asset as stored: with the normalized words of its code, name, make, model, serial and plate (search index). */
export type StoredAsset = AssetRow & { words: string[] };

/**
 * A truck for the weighbridge desk (P3.5, Weighbridge `trucks`, ADR-0045 §5): the company's, with its plate's search
 * key (letters and digits, upper case), the registered tare and the legal payload in kg (decimal strings).
 */
export interface TruckRow { id: string; plate: string; plateKey: string; status: string; tareKg: string | null; tareOn: string | null; maxPayloadKg: string | null }

/** A customer who may load at the desk's site (Sales `customers`): basis `t` or `m3-loose`; a blocked one asks for an override. */
export interface CustomerRow { id: string; code: string; legalName: string; basis: string; blocked: boolean; blockedReason: string | null }

/** An active product (Sales `products`), sold per `saleUnit` (`t` or `m3-loose`). */
export interface ProductRow { id: string; code: string; name: string; saleUnit: string; materialId: string }

/** A price list version of the desk's site (Sales `prices`): the site's (no customer) or a customer's, from `effectiveFrom`. */
export interface PriceRow {
  id: string;
  customerId: string | null;
  currency: string;
  effectiveFrom: string;
  /** The unit price as the server's decimal came: a JSON number (at most 4 decimals), or text. */
  lines: { productId: string; unitPrice: string | number }[];
}

/**
 * An open sales order of the desk's site (Sales `orders`, P3.6 slice 8, ADR-0051 §5), whole at every pull: its customer
 * and product, the quantity in its `unit` (`t` or `m3-loose`), its window, what its synced tickets `delivered`, and its
 * `limit` (the quantity with the company's tolerance). Decimals as the server's came: a JSON number, or text.
 */
export interface OrderRow {
  id: string;
  customerId: string;
  productId: string;
  reference: string | null;
  quantity: string | number;
  unit: string;
  deliverFrom: string;
  deliverTo: string;
  delivered: string | number;
  limit: string | number;
}

/** One of the desk's open number blocks (ADR-0043): its range, and the next number this desk gives from it. */
export interface DeskBlock { id: string; first: number; last: number; next: number }

/**
 * How a weighbridge desk numbers its tickets (P3.5 slice 6, ADR-0043), as it last heard from the server: the company's
 * policy for a desk with no number left, whether a single pass on the registered tare is allowed, its open blocks, and
 * its own sequence of provisional numbers. Kept on the desk only.
 */
export interface DeskNumberingRecord {
  id: "this";
  policy: "online_only" | "provisional_allowed";
  storedTareAllowed: boolean;
  blocks: DeskBlock[];
  /** The sequence of this desk's next provisional number (`P-{desk}-{sequence}`), from 1. */
  provisionalNext: number;
  refreshedAt: string;
}

/**
 * The print copy of a ticket the desk signed (P3.5 slice 7, ADR-0045 §13): what the printed ticket shows, as it was at
 * signing, so the desk prints and reprints it offline. The signed record itself is the outbox command's (`commandId`).
 * The price only when the weighmaster who signed may read it. Kept on the desk only.
 */
export interface DeskTicketRecord {
  id: string;
  commandId: string;
  number: { number: number } | { provisionalNumber: string };
  plate: string;
  direction: "outbound" | "inbound";
  product: string;
  customer: string | null;
  driver: string | null;
  first: { kg: string; at: string };
  second: { kg: string; at: string };
  netKg: number;
  /** Who signed: name and employee ID. */
  weighmaster: string;
  price: { unitPrice: string; currency: string; saleUnit: string; amount: string | null } | null;
  flags: string[];
  signedAt: string;
  /** Whether the customer or driver signed too (P3.5 slice 8); absent on copies kept before. */
  customerSigned?: boolean;
  /**
   * The weighmaster's time at the desk for this truck, in ms (P3.5 slice 10, TC-P3-WB-020): the first pass and the
   * second, without the loading between them; and whether the desk was online at signing. Absent on copies kept before.
   */
  deskTime?: { ms: number; online: boolean };
  /**
   * The reversal the weighmaster signed for this ticket (P3.6 slice 3, ADR-0051 §1): its ID, its command, why, and when.
   * A controller decides on it in the portal. Absent while the ticket is not reversed.
   */
  reversal?: { id: string; commandId: string; reason: string; signedAt: string };
  /** The original ticket and its effective reversal, when this ticket corrects one (P3.6 slice 5, ADR-0051 §3). */
  corrects?: TicketCorrection;
  /** The sales order the ticket delivers against (P3.6 slice 8), if any. */
  orderId?: string;
}

/** What a corrected ticket replaces (ADR-0051 §3): the original ticket and its effective reversal. */
export interface TicketCorrection { ticketId: string; reversalId: string }

/**
 * A reversal of the desk's site as the server holds it (Weighbridge `reversals`, P3.6 slice 5): the original ticket,
 * whether a controller countersigned or declined it, and why it was declined.
 */
export interface ReversalRow { id: string; ticketId: string; status: "pending" | "effective" | "declined"; declineReason?: string | null }

/** What a field user may read on the desk's site (Identity `fieldAccess`): sensitive fields such as `sales.prices.unit-price`. */
export interface FieldAccessRow { id: string; reads: string[] }

/**
 * A truck on the scale between its two passes (P3.5, ADR-0045 §6): its first pass, kept on the desk only until the
 * second pass signs the ticket (a first pass is not a ticket; lost with the device, the truck is weighed again).
 * `kg` is a decimal string; `photo` is the indicator photo with its capture record, as the app took it.
 */
export interface OpenTruckRecord {
  /** The ticket's ID, given at the first pass (UUIDv7). */
  id: string;
  truckId: string;
  plate: string;
  /** `outbound` (a sale: empty first), `inbound` (a supply: full first). */
  direction: "outbound" | "inbound";
  customerId: string | null;
  productId: string;
  driver: string | null;
  firstPass: { kg: string; at: string; photo: unknown };
  /** Who weighed it (the unlocked person). */
  weighmasterId: string;
  /** The weighmaster's time at the desk on the first pass, in ms (P3.5 slice 10); absent when not measured. */
  firstPassMs?: number;
  /** The original ticket and its effective reversal, when this weighing corrects one (P3.6 slice 5). */
  corrects?: TicketCorrection;
  /** The sales order the weighmaster chose on the first pass (P3.6 slice 8), if any. */
  orderId?: string;
}

/** What a weighbridge desk downloads besides the field collections (a field tablet never gets them). */
export const deskCollections = ["trucks", "customers", "products", "prices", "fieldAccess", "reversals", "orders"] as const;

/** What a store tablet downloads besides the field collections (ADR-0059 §9). */
export const storeCollections = ["stores", "stockItems", "stock"] as const;

export const collections = ["sites", "shiftPatterns", "assets", "meters", "materials", "users", "meterStates", "nonWorkingDays", "checklistTemplates", "safetyHolds", "reviewOutcomes", "notices", "fuelStorages", "fuelCalibrations", "lastRefuels", "workOrders"] as const;
export type Collection = (typeof collections)[number] | (typeof deskCollections)[number] | (typeof storeCollections)[number];

/** Everything a tablet of this role downloads at each pull. */
export function collectionsOf(role: DeviceRole | undefined): readonly Collection[] {
  switch (role) {
    case "weighbridge": return [...collections, ...deskCollections];
    case "store": return [...collections, ...storeCollections];
    default: return collections;
  }
}

export interface SyncStateRecord {
  collection: Collection;
  cursor: string | null;
  lastSuccessAt: string | null;
  lastFullAt: string | null;
}

/** A field user's unlock history on this tablet (US-P1-OFF-04): lockout and the 72 h offline window. */
export interface UnlockRecord {
  userId: string;
  /** Server time of the last online unlock on this tablet; offline unlock is refused without one or after 72 h. */
  lastOnlineAt: string | null;
  failures: number;
  lockedUntil: string | null;
}

/**
 * Where a command stands (ADR-0031 §3–§4): `pending` (to upload, also after a retryable rejection), `waiting` (the
 * server holds it until an earlier number arrives), `confirmed` (stored: accepted, flagged or already there) or
 * `rejected` (refused for good; kept on the tablet with its evidence and shown).
 */
export type OutboxStatus = "pending" | "waiting" | "confirmed" | "rejected";

/** A signed command (P2.2). It leaves the outbox only by being confirmed; the record stays as the tablet's history. */
export interface OutboxRecord {
  commandId: string;
  sequence: number;
  type: string;
  payload: unknown;
  deviceTime: string;
  signature: string;
  status: OutboxStatus;
  /** Uploads that ended in a retryable rejection. */
  attempts: number;
  /** The server's last code for it (a rejection), or null. */
  code: string | null;
  /** Why a confirmed command was flagged for review (`conflict`). */
  flags: string[];
  /** When the server last answered about it. */
  answeredAt: string | null;
  /** SHA-256 (hex) of the evidence blobs its payload names. */
  blobs: string[];
}

/**
 * An evidence blob (ADR-0032 §6): the exact bytes whose hash the command signed, until 7 days after every command
 * naming it is confirmed; a small thumbnail stays for the tablet's history.
 */
export interface BlobRecord {
  sha256: string;
  /** Null once purged. */
  content: Uint8Array | null;
  size: number;
  contentType: string;
  thumbnail: Uint8Array | null;
  uploadedAt: string | null;
  /** When the bytes may go (7 days after confirmation); null while a command naming it is not confirmed. */
  purgeAfter: string | null;
}

/**
 * A form an operator has begun and not signed (P2.5, US-P2-FO-01 AC6): one per operator and form, written at every
 * step, never sent. It survives an auto-lock and a closed app; only the same operator reopens it (T-01). `values`
 * belong to the form (the start screen's machine, value, fuel, remarks and photo).
 */
export interface DraftRecord {
  /** `{operatorId}:{form}`. */
  id: string;
  operatorId: string;
  form: string;
  updatedAt: string;
  values: Record<string, unknown>;
}

export type KarryOfflineDb = Dexie & {
  device: EntityTable<DeviceRecord, "id">;
  settings: EntityTable<SettingsRecord, "id">;
  sites: EntityTable<SiteRow, "id">;
  shiftPatterns: EntityTable<ShiftPatternRow, "id">;
  assets: EntityTable<StoredAsset, "id">;
  meters: EntityTable<MeterRow, "id">;
  materials: EntityTable<MaterialRow, "id">;
  users: EntityTable<FieldUserRow, "id">;
  meterStates: EntityTable<MeterStateRow, "id">;
  nonWorkingDays: EntityTable<NonWorkingDayRow, "id">;
  checklistTemplates: EntityTable<ChecklistTemplateRow, "id">;
  safetyHolds: EntityTable<SafetyHoldRow, "id">;
  reviewOutcomes: EntityTable<ReviewOutcomeRow, "id">;
  notices: EntityTable<NoticeRow, "id">;
  fuelStorages: EntityTable<FuelStorageRow, "id">;
  fuelCalibrations: EntityTable<FuelCalibrationRow, "id">;
  lastRefuels: EntityTable<LastRefuelRow, "id">;
  workOrders: EntityTable<WorkOrderRow, "id">;
  trucks: EntityTable<TruckRow, "id">;
  customers: EntityTable<CustomerRow, "id">;
  products: EntityTable<ProductRow, "id">;
  prices: EntityTable<PriceRow, "id">;
  fieldAccess: EntityTable<FieldAccessRow, "id">;
  reversals: EntityTable<ReversalRow, "id">;
  orders: EntityTable<OrderRow, "id">;
  stores: EntityTable<StoreRow, "id">;
  stockItems: EntityTable<StockItemRow, "id">;
  stock: EntityTable<StockRow, "id">;
  numbering: EntityTable<DeskNumberingRecord, "id">;
  deskTickets: EntityTable<DeskTicketRecord, "id">;
  openTrucks: EntityTable<OpenTruckRecord, "id">;
  noticeReads: EntityTable<NoticeReadRecord, "id">;
  drafts: EntityTable<DraftRecord, "id">;
  syncState: EntityTable<SyncStateRecord, "collection">;
  unlocks: EntityTable<UnlockRecord, "userId">;
  outbox: EntityTable<OutboxRecord, "commandId">;
  blobs: EntityTable<BlobRecord, "sha256">;
};

/** The schema versions of P3.9, after v15. */
function fuelVersions(db: Dexie) {
  // v16 (P3.9): the site's active tanks and bowsers and their calibration tables, filled by the next pull (a snapshot: the new collections make the tablet's sync state incomplete).
  db.version(16).stores({
    fuelStorages: "id, siteId",
    fuelCalibrations: "id, storageId",
  });
  db.version(17).stores({ lastRefuels: "id" });
}

/** The schema version of P4.7. */
function maintenanceVersions(db: Dexie) {
  // v18 (P4.7): the site's scheduled and in-progress work orders, filled by the next pull (the new collection makes the tablet's sync state incomplete, so it asks for a snapshot).
  db.version(18).stores({ workOrders: "id, assetId, status" });
}

/** The schema version of P5.4. */
function storeVersions(db: Dexie) {
  // v19 (P5.4): the store tablet's stores, items and stock, by item and by store; empty on the other tablets.
  db.version(19).stores({ stores: "id", stockItems: "id, code", stock: "id, itemId, [warehouseId+itemId]" });
}

/**
 * Opens the tablet's database, schema v19 (ADR-0028 §5; v2 adds the evidence blobs of P2.2, ADR-0032; v3 the meter states, v4 the non-working days and v5 the drafts of P2.5; v6 the checklists and safety holds of P2.6; v7 the review outcomes of P2.8; v8 the notices of P2.10; v9 to v13 the weighbridge desk's data, open trucks, field access, numbering and print copies of P3.5; v14 the reversals and v15 the sales orders of P3.6; v16 the fuel storages and their calibration tables of P3.9; v17 the machines' last refuels; v18 the work orders of P4.7; v19 the store tablet's stock of P5.4). Indexes serve the offline screens: machines by code, label
 * code, site and words (multi-entry); users by employee ID; meters by machine; the outbox by sequence.
 */
export function openOfflineDb(name = "karry-field"): KarryOfflineDb {
  const db = new Dexie(name) as KarryOfflineDb;
  db.version(1).stores({
    device: "id",
    settings: "id",
    sites: "id, code",
    shiftPatterns: "id, siteId",
    assets: "id, code, labelCode, siteId, *words",
    meters: "id, assetId",
    materials: "id, code",
    users: "id, &employeeId",
    syncState: "collection",
    unlocks: "userId",
    outbox: "commandId, &sequence, status",
  });
  // v2 (P2.2): evidence blobs; outbox records gain their answer (no v1 record exists: v1 never wrote the outbox).
  db.version(2).stores({
    outbox: "commandId, &sequence, status",
    blobs: "sha256, purgeAfter",
  });
  // v3 (P2.5): where each meter stands, for the start and end screens; filled by the next pull.
  db.version(3).stores({
    meterStates: "id",
  });
  // v4 (P2.5): the site's non-working days, so the tablet resolves the shift as the server does.
  db.version(4).stores({
    nonWorkingDays: "id, siteId",
  });
  // v5 (P2.5): forms begun and not signed, per operator.
  db.version(5).stores({
    drafts: "id, operatorId",
  });
  // v6 (P2.6): the newest checklist per machine type and the open safety holds; filled by the next pull.
  db.version(6).stores({
    checklistTemplates: "id, &assetType",
    safetyHolds: "id, assetId",
  });
  // v7 (P2.8): controllers' decisions on the site's entries, by entry; filled by the next pull.
  db.version(7).stores({
    reviewOutcomes: "id, recordId",
  });
  // v8 (P2.10): notices for the site's tablet people, by person, and which ones were read here.
  db.version(8).stores({
    notices: "id, recipientId",
    noticeReads: "id",
  });
  // v9 (P3.5): the weighbridge desk's trucks (by plate key), customers, products and price versions; filled by the next pull.
  db.version(9).stores({
    trucks: "id, plateKey",
    customers: "id, code",
    products: "id, code",
    prices: "id, customerId",
  });
  // v10 (P3.5): trucks between their two passes, by truck.
  db.version(10).stores({
    openTrucks: "id, truckId",
  });
  // v11 (P3.5): what each field user may read on the desk's site; filled by the next pull.
  db.version(11).stores({
    fieldAccess: "id",
  });
  // v12 (P3.5): how the desk numbers its tickets, its blocks and provisional sequence; filled when it is online.
  db.version(12).stores({
    numbering: "id",
  });
  // v13 (P3.5): the print copies of the tickets the desk signed, newest by signing time.
  db.version(13).stores({
    deskTickets: "id, signedAt",
  });
  // v14 (P3.6): the site's reversals and the controllers' decisions on them; filled by the next pull.
  db.version(14).stores({
    reversals: "id, ticketId",
  });
  // v15 (P3.6): the site's open sales orders, by customer, filled by the next pull; the signed tickets by order.
  db.version(15).stores({
    orders: "id, customerId",
    deskTickets: "id, signedAt, orderId",
  });
  fuelVersions(db);
  maintenanceVersions(db);
  storeVersions(db);
  return db;
}
