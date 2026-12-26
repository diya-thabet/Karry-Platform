import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, storeKey, type DeliveryLinePrice, type SignedDelivery } from "./api";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "../app/useKeptKey";

const deliveriesKey = (store: StoreRef) => ["inventory", "stores", store.id, "signed-deliveries"] as const;

/** The goods signed for on a tablet in this store: those that wait for their prices first, then those settled. */
export function useSignedDeliveries(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: deliveriesKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/signed-deliveries", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** Those that still wait. */
export function useWaitingDeliveries(store: StoreRef): SignedDelivery[] {
  return (useSignedDeliveries(store).data ?? []).filter((one) => one.status === "open");
}

const plain = (text: string) => text.trim().toUpperCase();

/** Whether a delivery came with this supplier's paper, however they are typed. */
export const isSamePaper = (delivery: SignedDelivery, paper: { supplier: string; reference: string }) =>
  plain(delivery.supplier) === plain(paper.supplier) && plain(delivery.reference) === plain(paper.reference);

/** Receives a signed delivery at its prices, or closes it with a reason. A refusal refreshes too: someone else may have settled it. */
export function useDeliverySettling(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const priceKey = useKeptKey();
  const closeKey = useKeptKey();
  const onSettled = async () => {
    for (const queryKey of [deliveriesKey(store), stockKey(store), storeKey(store.id)]) {
      await queryClient.invalidateQueries({ queryKey });
    }
  };
  const price = useMutation({
    mutationFn: (what: { signedDeliveryId: string; lines: DeliveryLinePrice[] }) => priceKey.send(what, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/signed-deliveries/{signedDeliveryId}/post", {
        params: { path: { warehouseId: store.id, signedDeliveryId: what.signedDeliveryId } }, headers, body: { lines: what.lines },
      })).data),
    onSettled,
  });
  const close = useMutation({
    mutationFn: (what: { signedDeliveryId: string; reason: string }) => closeKey.send(what, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/signed-deliveries/{signedDeliveryId}/close", {
        params: { path: { warehouseId: store.id, signedDeliveryId: what.signedDeliveryId } }, headers, body: { reason: what.reason },
      })).data),
    onSettled,
  });
  return { price, close };
}
