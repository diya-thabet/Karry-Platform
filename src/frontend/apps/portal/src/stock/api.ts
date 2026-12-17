import { useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type Store = components["schemas"]["WarehouseResponse"];
export type Keeper = components["schemas"]["KeeperResponse"];
export type KeeperCandidate = components["schemas"]["KeeperCandidate"];

export const InventoryFeature = "inventory";
export const StoresReadPermission = "inventory.stores.read";
export const StoresManagePermission = "inventory.stores.manage";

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
