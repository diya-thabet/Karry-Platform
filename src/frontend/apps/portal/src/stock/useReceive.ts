import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useRef } from "react";
import { useApi } from "../app/api";
import { stockKey, storeKey, type ReceiptInput } from "./api";

/**
 * Posts goods received. A posting cannot be taken back, so a form keeps one `Idempotency-Key` for as long as what it
 * sends does not change: sending the same receipt again (a retry after a timeout) replays the first, it never posts
 * a second.
 */
export function useReceive(storeId: string) {
  const api = useApi();
  const queryClient = useQueryClient();
  const last = useRef<{ body: string; key: string } | null>(null);
  return useMutation({
    mutationFn: async (input: ReceiptInput) => {
      const body = JSON.stringify(input);
      if (last.current?.body !== body) {
        last.current = { body, key: globalThis.crypto.randomUUID() };
      }

      const answer = await api.POST("/api/v1/inventory/warehouses/{warehouseId}/receipts", {
        params: { path: { warehouseId: storeId } },
        headers: { "Idempotency-Key": last.current.key },
        body: input,
      });
      return answer.data;
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: stockKey(storeId) });
      await queryClient.invalidateQueries({ queryKey: storeKey(storeId) });
    },
  });
}
