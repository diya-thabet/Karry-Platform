import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useApi } from "../app/api";
import { storeKey, type ReceiptInput } from "./api";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "../app/useKeptKey";

/** Posts goods received, with the kept key of {@link useKeptKey}. */
export function useReceive(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  return useMutation({
    mutationFn: (input: ReceiptInput) => key.send(input, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/receipts", {
        params: { path: { warehouseId: store.id } },
        headers,
        body: input,
      })).data),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: stockKey(store) });
      await queryClient.invalidateQueries({ queryKey: storeKey(store.id) });
    },
  });
}
