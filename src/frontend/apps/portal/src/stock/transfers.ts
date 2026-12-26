import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, StockTransferPermission } from "./api";
import { today } from "./receiveDraft";
import { stockKey, type StoreRef } from "./stockApi";
import type { Transfer, TransferInput, TransferReceipt, TransferSettlementInput } from "./transferApi";
import { useKeptKey } from "../app/useKeptKey";

const transfersKey = ["inventory", "transfers"] as const;

/** The transfers in and out of a store, newest first as the API gives them. */
export function useTransfers(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...transfersKey, "of", store.id],
    queryFn: async () => (await api.GET("/api/v1/inventory/transfers", { params: { query: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

export function useTransfer(transferId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...transfersKey, "one", transferId],
    queryFn: async () => (await api.GET("/api/v1/inventory/transfers/{transferId}", { params: { path: { transferId } } })).data ?? null,
    enabled: can(StockReadPermission),
  });
}

/** The stores this one may send to: their names and sites, never what they hold. */
export function useDestinations(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...transfersKey, "destinations", store.id],
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/transfer-destinations", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockTransferPermission),
  });
}

/** Those on the road to this store. */
export const comingTo = (store: StoreRef, transfers: readonly Transfer[]) => transfers.filter((one) => one.status === "dispatched" && one.toWarehouseId === store.id);

/** Still on the road after the day it was expected. */
export const isLate = (transfer: Transfer) => transfer.status === "dispatched" && transfer.expectedOn < today();

export function usePrepareTransfer() {
  const api = useApi();
  const queryClient = useQueryClient();
  const kept = useKeptKey();
  return useMutation({
    mutationFn: (body: TransferInput) => kept.send(body, async (headers) => (await api.POST("/api/v1/inventory/transfers", { headers, body })).data),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: transfersKey }),
  });
}

/** Moves a transfer on. A refusal refreshes too: someone else may have moved it already. */
export function useTransferMoves(transfer: Transfer) {
  const api = useApi();
  const queryClient = useQueryClient();
  const [stepKey, receiveKey, settleKey] = [useKeptKey(), useKeptKey(), useKeptKey()];
  const params = { path: { transferId: transfer.id } };
  const onSettled = async () => {
    for (const queryKey of [transfersKey, stockKey({ id: transfer.fromWarehouseId }), stockKey({ id: transfer.toWarehouseId })]) {
      await queryClient.invalidateQueries({ queryKey });
    }
  };
  const step = useMutation({
    mutationFn: (to: "dispatch" | "cancel") => stepKey.send(to, async (headers) => (await api.POST(`/api/v1/inventory/transfers/{transferId}/${to}`, { params, headers })).data),
    onSettled,
  });
  const receive = useMutation({
    mutationFn: (body: TransferReceipt) => receiveKey.send(body, async (headers) => (await api.POST("/api/v1/inventory/transfers/{transferId}/receive", { params, headers, body })).data),
    onSettled,
  });
  const settle = useMutation({
    mutationFn: (body: TransferSettlementInput) => settleKey.send(body, async (headers) => (await api.POST("/api/v1/inventory/transfers/{transferId}/settle", { params, headers, body })).data),
    onSettled,
  });
  return { step, receive, settle };
}
