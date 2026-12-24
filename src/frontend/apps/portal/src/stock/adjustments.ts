import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, type AdjustmentInput } from "./api";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "./useKeptKey";

const adjustmentsKey = (store: StoreRef) => ["inventory", "stores", store.id, "adjustments"] as const;

/** The corrections asked for in the store, newest first as the API gives them. */
export function useAdjustments(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: adjustmentsKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/adjustments", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** Submits, approves and rejects corrections. A refused approval refreshes too: the stock has moved since. */
export function useAdjustmentMoves(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  const path = { warehouseId: store.id };
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: adjustmentsKey(store) });
    await queryClient.invalidateQueries({ queryKey: stockKey(store) });
  };
  const submit = useMutation({
    mutationFn: async (body: AdjustmentInput) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/adjustments", { params: { path }, headers: { "Idempotency-Key": key.of(body) }, body })).data,
    onSuccess: async () => { key.posted(); await refresh(); },
  });
  const approve = useMutation({
    mutationFn: async (adjustmentId: string) => (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/adjustments/{adjustmentId}/approve", { params: { path: { ...path, adjustmentId } } })).data,
    onSettled: refresh,
  });
  const reject = useMutation({
    mutationFn: async (decision: { adjustmentId: string; reason: string }) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/adjustments/{adjustmentId}/reject", { params: { path: { ...path, adjustmentId: decision.adjustmentId } }, body: { reason: decision.reason } })).data,
    onSettled: refresh,
  });
  return { submit, approve, reject };
}
