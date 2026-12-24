import { useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type Store = components["schemas"]["WarehouseResponse"];
export type Keeper = components["schemas"]["KeeperResponse"];
export type KeeperCandidate = components["schemas"]["KeeperCandidate"];
export type Item = components["schemas"]["StockItemResponse"];
export type ItemInput = components["schemas"]["ItemInput"];
export type StockRow = components["schemas"]["StockResponse"];
export type Bin = components["schemas"]["BinResponse"];
export type Opening = components["schemas"]["OpeningResponse"];
export type Issue = components["schemas"]["StockIssueResponse"];
export type IssueInput = components["schemas"]["StockIssueRequest"];
export type SignedLine = components["schemas"]["IssueLineInput"];
export type IssueCorrection = components["schemas"]["IssueCorrection"];
/** An issue signed on a store tablet that the stock could not post, or could not at first. */
export type Unposted = components["schemas"]["UnpostedIssueResponse"];
/** Goods signed for on a store tablet: they wait for their prices, or did. */
export type SignedDelivery = components["schemas"]["SignedDeliveryResponse"];
export type DeliveryLinePrice = components["schemas"]["DeliveryLinePrice"];
export type StockReturn = components["schemas"]["StockReturnResponse"];
export type ReturnLineInput = components["schemas"]["ReturnLineInput"];
export type Adjustment = components["schemas"]["StockAdjustmentResponse"];
export type AdjustmentInput = components["schemas"]["StockAdjustmentRequest"];
export type BinMove = components["schemas"]["BinMoveResponse"];
export type BinMoveInput = components["schemas"]["BinMoveRequest"];
export type WornParts = components["schemas"]["WornPartsResponse"];
export type WornPartsInput = components["schemas"]["WornPartsRequest"];
export type ReceiptInput = components["schemas"]["ReceiptInput"];
export type ReceiptLineInput = components["schemas"]["ReceiptLineInput"];

export const InventoryFeature = "inventory";
export const MultiStoreFeature = "inventory.multi-store";
export const StoresReadPermission = "inventory.stores.read";
export const StoresManagePermission = "inventory.stores.manage";

export const StockReadPermission = "inventory.stock.read";
export const StockReceivePermission = "inventory.stock.receive";
export const StockIssuePermission = "inventory.stock.issue";
export const StockTransferPermission = "inventory.stock.transfer";
export const TransfersSettlePermission = "inventory.transfers.settle";
export const StockAdjustPermission = "inventory.stock.adjust";
export const StockApproveAdjustmentPermission = "inventory.stock.approve-adjustment";
export const StockApproveOpeningPermission = "inventory.stock.approve-opening";

export const ItemsReadPermission = "inventory.items.read";
export const ItemsManagePermission = "inventory.items.manage";

const storeKinds = ["site", "central", "workshop", "quarantine"] as const;

/** The kinds a store may be given: any for a new one; a quarantine store stays one and no other becomes one. */
export const kindsFor = (store: Store | null) => storeKinds.filter((kind) => !store || (kind === "quarantine") === (store.kind === "quarantine"));

/** Whether goods and opening balances go into the store: a quarantine store takes worn parts only. */
export const takesGoods = (store: Store) => store.status === "active" && store.kind !== "quarantine";

export const storesKey = ["inventory", "stores"] as const;
export const storeKey = (id: string) => ["inventory", "stores", id] as const;
export const keepersKey = (id: string) => ["inventory", "stores", id, "keepers"] as const;

/** The stores the person may see; archived ones on request. Nothing is asked without the permission. */
export function useStores(includeArchived: boolean) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...storesKey, { includeArchived }],
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses", { params: { query: { includeArchived } } })).data?.items ?? [],
    enabled: can(StoresReadPermission),
  });
}

/** Puts a saved store where the screens read it. */
export function useRefreshStore() {
  const queryClient = useQueryClient();
  return async (saved: Store) => {
    await queryClient.invalidateQueries({ queryKey: storesKey });
    queryClient.setQueryData(storeKey(saved.id), saved);
  };
}

export const itemsKey = ["inventory", "items"] as const;
export const itemKey = (id: string) => ["inventory", "items", id] as const;

/** The company's items; archived ones on request. Nothing is asked without the permission. */
export function useItems(includeArchived: boolean) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...itemsKey, { includeArchived }],
    queryFn: async () => (await api.GET("/api/v1/inventory/items", { params: { query: { includeArchived } } })).data?.items ?? [],
    enabled: can(ItemsReadPermission),
  });
}

/** Puts a saved item where the screens read it. */
export function useRefreshItem() {
  const queryClient = useQueryClient();
  return async (saved: Item) => {
    await queryClient.invalidateQueries({ queryKey: itemsKey });
    queryClient.setQueryData(itemKey(saved.id), saved);
  };
}
