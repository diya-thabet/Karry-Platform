import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useApi } from "../app/api";
import { storeKey, type ReceiptInput } from "./api";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "./useKeptKey";

/** Posts goods received, with the kept key of {@link useKeptKey}. */
export function useReceive(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  return useMutation({
    mutationFn: async (input: ReceiptInput) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/receipts", {
        params: { path: { warehouseId: store.id } },
        headers: { "Idempotency-Key": key.of(input) },
        body: input,
      })).data,
    onSuccess: async () => {
      key.posted();
      await queryClient.invalidateQueries({ queryKey: stockKey(store) });
      await queryClient.invalidateQueries({ queryKey: storeKey(store.id) });
    },
  });
}
