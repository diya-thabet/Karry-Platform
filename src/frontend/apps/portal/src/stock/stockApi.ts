import { useQuery } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, StoresReadPermission, storeKey } from "./api";

/** What the screens of a store's stock need to know of it: which one. */
export interface StoreRef {
  id: string;
}

export const stockKey = (store: StoreRef) => ["inventory", "stores", store.id, "stock"] as const;
export const binsKey = (store: StoreRef) => ["inventory", "stores", store.id, "bins"] as const;

/** One store, as the screens of its stock read it. */
export function useStore(store: StoreRef) {
  const api = useApi();
  return useQuery({
    queryKey: storeKey(store.id),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}", { params: { path: { warehouseId: store.id } } })).data ?? null,
  });
}

/** What the store holds. Nothing is asked without the permission. */
export function useStock(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: stockKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/stock", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** The bins of the store, archived ones too; a store without bins takes none. */
export function useBins(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: binsKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/bins", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StoresReadPermission),
  });
}

export const openingsKey = (store: StoreRef) => ["inventory", "stores", store.id, "openings"] as const;

/** The opening balances of the store, newest first as the API gives them. Nothing is asked without the permission. */
export function useOpenings(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: openingsKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/openings", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}
