import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useApi } from "../app/api";
import type { ReceiptLineInput } from "./api";
import { openingsKey, stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "./useKeptKey";

/** Submits, approves and rejects the opening balances of one store; each answer refreshes the list (and an approval, the stock). */
export function useOpeningMoves(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  const path = { warehouseId: store.id };
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: openingsKey(store) });
    await queryClient.invalidateQueries({ queryKey: stockKey(store) });
  };
  const submit = useMutation({
    mutationFn: async (lines: ReceiptLineInput[]) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/openings", { params: { path }, headers: { "Idempotency-Key": key.of(lines) }, body: { lines } })).data,
    onSuccess: async () => { key.posted(); await refresh(); },
  });
  const approve = useMutation({
    mutationFn: async (openingId: string) => (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/openings/{openingId}/approve", { params: { path: { ...path, openingId } } })).data,
    onSuccess: refresh,
  });
  const reject = useMutation({
    mutationFn: async (decision: { openingId: string; reason: string }) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/openings/{openingId}/reject", { params: { path: { ...path, openingId: decision.openingId } }, body: { reason: decision.reason } })).data,
    onSuccess: refresh,
  });
  return { submit, approve, reject };
}
