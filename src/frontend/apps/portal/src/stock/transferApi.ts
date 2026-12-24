import type { ApiClient } from "@karry/api-client";

/** Transfers between stores, until the generated client has them. Then: `components["schemas"][…]` for the types, and `transferClient(api)` becomes `api`. */
type Amount = number | string;

export interface TransferLine {
  siteId: string | null;
  itemId: string;
  itemCode: string;
  /** In the item's base unit. */
  quantity: Amount;
  unit: string;
  /** Null until it is dispatched, and for those who may not see costs. */
  value?: Amount | null;
  binId?: string | null;
  lot?: string | null;
  serials?: string[];
}

export interface Transfer {
  id: string;
  siteId: string | null;
  number: string;
  status: "prepared" | "dispatched" | "received" | "cancelled";
  fromWarehouseId: string;
  fromName: string;
  toWarehouseId: string;
  toName: string;
  carrier?: string | null;
  vehicle?: string | null;
  driver?: string | null;
  expectedOn: string;
  note?: string | null;
  lines: TransferLine[];
  currency: string;
  total?: Amount | null;
  preparedAt: string;
  preparedBy?: string | null;
  dispatchedAt?: string | null;
  dispatchedBy?: string | null;
  receivedAt?: string | null;
  receivedBy?: string | null;
  cancelledAt?: string | null;
  cancelledBy?: string | null;
}

export interface Destination { id: string; name: string; siteId: string; siteName: string }

export interface TransferLineInput { itemId: string; quantity: Amount; pack: string | null; binId: string | null; lot: string | null; serials: string[] | null }

export interface TransferInput {
  fromWarehouseId: string;
  toWarehouseId: string;
  carrier: string | null;
  vehicle: string | null;
  driver: string | null;
  expectedOn: string;
  note: string | null;
  lines: TransferLineInput[];
}

export interface ArrivedLine { line: number; binId: string | null }

interface Answer<T> { data?: T }
interface Keyed { headers: { "Idempotency-Key": string } }
interface OfTransfer { params: { path: { transferId: string } } }

interface TransferClient {
  GET(path: "/api/v1/inventory/transfers", init: { params: { query: { warehouseId: string } } }): Promise<Answer<{ items: Transfer[] }>>;
  GET(path: "/api/v1/inventory/transfers/{transferId}", init: OfTransfer): Promise<Answer<Transfer>>;
  GET(path: "/api/v1/inventory/warehouses/{warehouseId}/transfer-destinations", init: { params: { path: { warehouseId: string } } }): Promise<Answer<{ items: Destination[] }>>;
  POST(path: "/api/v1/inventory/transfers", init: Keyed & { body: TransferInput }): Promise<Answer<Transfer>>;
  POST(path: "/api/v1/inventory/transfers/{transferId}/cancel" | "/api/v1/inventory/transfers/{transferId}/dispatch", init: Keyed & OfTransfer & { body: Record<string, never> }): Promise<Answer<Transfer>>;
  POST(path: "/api/v1/inventory/transfers/{transferId}/receive", init: Keyed & OfTransfer & { body: { lines: ArrivedLine[] } }): Promise<Answer<Transfer>>;
}

export const transferClient = (api: ApiClient) => api as unknown as TransferClient;
