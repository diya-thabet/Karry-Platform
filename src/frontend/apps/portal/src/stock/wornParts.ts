import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, type Item, type WornPartsInput } from "./api";
import { targetInput, type PartsTarget } from "./partsTarget";
import { emptyLine, toLines, type ReceiptLineRow } from "./receiveDraft";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "./useKeptKey";

export const wornConditions = ["refurbish", "scrap"] as const;

export interface WornRow extends ReceiptLineRow {
  condition: string;
}

export interface WornDraft extends PartsTarget {
  note: string;
  lines: WornRow[];
}

export const emptyWornLine = (key: number): WornRow => ({ ...emptyLine(key), condition: "refurbish" });

export const emptyWorn = (): WornDraft => ({ target: "order", workOrderId: "", assetId: "", note: "", lines: [emptyWornLine(0)] });

export function toWorn(draft: WornDraft, items: readonly Item[]): WornPartsInput {
  const lines = toLines(draft.lines, items).map(({ itemId = "", quantity = "0", lot = null, serials = null, binId = null }, index) => ({
    itemId, quantity, condition: draft.lines[index]?.condition ?? null, lot, serials, binId,
  }));
  return { ...targetInput(draft), note: draft.note.trim() || null, lines };
}

const wornKey = (store: StoreRef) => ["inventory", "stores", store.id, "worn-parts"] as const;

/** The worn parts put in the quarantine store, newest first as the API gives them. */
export function useWornParts(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: wornKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/worn-parts", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

export function useTakeWorn(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  return useMutation({
    mutationFn: async (body: WornPartsInput) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/worn-parts", { params: { path: { warehouseId: store.id } }, headers: { "Idempotency-Key": key.of(body) }, body })).data,
    onSuccess: async () => {
      key.posted();
      await queryClient.invalidateQueries({ queryKey: wornKey(store) });
      await queryClient.invalidateQueries({ queryKey: stockKey(store) });
    },
  });
}
