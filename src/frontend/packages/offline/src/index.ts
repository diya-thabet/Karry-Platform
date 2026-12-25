// The field tablet's database (Dexie schema v2), its reference data (ADR-0028 §5) and its outbox of signed commands with their evidence (P2.2).
// Source-first internal package: apps import TypeScript directly, no build step.
export { applyChanges, lastRefresh, type ChangeSet } from "./reference";
export { assetByLabel, plateKey, searchAssets, searchTrucks, userByEmployeeId, words } from "./search";
export { calibrationInForce, litresAt } from "./fuel";
export { markNoticeRead, unreadNotices, watchNotices } from "./notices";
export {
  applyReceipts, applySubmissions, batchLimits, blobContentTypes, commandBody, enqueue, enqueueWith, keepConfirmedBlobsMs, markUploaded, maxBlobBytes, nextBatch,
  outboxSummary, purgeBlobs, sha256Hex, uuidv7, watchOutbox, watchQuery,
  type Batch, type BlobContentType, type CommandReceipt, type AlongsideWrite, type EnqueueInput, type EvidenceInput, type OutboxSummary, type SubmissionRow, type UploadedCommand,
} from "./outbox";
export {
  collections, collectionsOf, deskCollections, openOfflineDb, storeCollections,
  type AssetRow, type BlobRecord, type ChecklistItemRow, type ChecklistTemplateRow, type DraftRecord, type NoticeReadRecord, type NoticeRow, type ReviewOutcomeRow, type SafetyHoldRow, type OutboxStatus, type Collection, type DeviceRecord, type FieldUserRow, type KarryOfflineDb, type MaterialRow, type MeterRow, type MeterStateRow, type NonWorkingDayRow, type OutboxRecord,
  type SettingsRecord, type ShiftPatternRow, type SiteRow, type StoredAsset, type SyncStateRecord, type UnlockRecord,
  type FuelCalibrationRow, type LastRefuelRow, type WorkOrderRow, type WorkTaskRow, type StoreRow, type StockItemRow, type StockRow, type FuelStorageRow, type CustomerRow, type DeviceRole, type OpenTruckRecord, type PriceRow, type FieldAccessRow, type DeskBlock, type DeskNumberingRecord, type DeskTicketRecord, type ProductRow, type ReversalRow, type OrderRow, type TicketCorrection, type TruckRow,
} from "./schema";
