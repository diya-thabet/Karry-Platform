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
export type ReceiptInput = components["schemas"]["ReceiptInput"];
export type ReceiptLineInput = components["schemas"]["ReceiptLineInput"];

export const InventoryFeature = "inventory";
export const StoresReadPermission = "inventory.stores.read";
export const StoresManagePermission = "inventory.stores.manage";

export const StockReadPermission = "inventory.stock.read";
export const StockReceivePermission = "inventory.stock.receive";

export const ItemsReadPermission = "inventory.items.read";
export const ItemsManagePermission = "inventory.items.manage";

export const storeKinds = ["site", "central", "workshop"] as const;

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

export const stockKey = (storeId: string) => ["inventory", "stores", storeId, "stock"] as const;
export const binsKey = (storeId: string) => ["inventory", "stores", storeId, "bins"] as const;

/** One store, as the screens of its stock read it. */
export function useStore(storeId: string) {
  const api = useApi();
  return useQuery({
    queryKey: storeKey(storeId),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}", { params: { path: { warehouseId: storeId } } })).data ?? null,
  });
}

/** What the store holds. Nothing is asked without the permission. */
export function useStock(storeId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: stockKey(storeId),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/stock", { params: { path: { warehouseId: storeId } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** The bins of the store, archived ones too; a store without bins takes none. */
export function useBins(storeId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: binsKey(storeId),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/bins", { params: { path: { warehouseId: storeId } } })).data?.items ?? [],
    enabled: can(StoresReadPermission),
  });
}
