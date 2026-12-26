import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, type IssueCorrection } from "./api";
import { useMoved } from "./issues";
import type { StoreRef } from "./stockApi";
import { useKeptKey } from "../app/useKeptKey";

const unpostedKey = (store: StoreRef) => ["inventory", "stores", store.id, "unposted"] as const;

/** The signed issues the stock could not post, those that wait first, then those settled. */
export function useUnposted(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: unpostedKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/unposted-issues", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** Posts a signed issue, or closes it with a reason. A refusal refreshes too: someone else may have settled it. */
export function useSettling(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const moved = useMoved(store);
  const postKey = useKeptKey();
  const closeKey = useKeptKey();
  const onSettled = async () => {
    await queryClient.invalidateQueries({ queryKey: unpostedKey(store) });
    await moved();
  };
  const post = useMutation({
    mutationFn: (what: { signedIssueId: string; corrections: IssueCorrection[] }) => postKey.send(what, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/unposted-issues/{signedIssueId}/post", {
        params: { path: { warehouseId: store.id, signedIssueId: what.signedIssueId } }, headers, body: { corrections: what.corrections },
      })).data),
    onSettled,
  });
  const close = useMutation({
    mutationFn: (what: { signedIssueId: string; reason: string }) => closeKey.send(what, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/unposted-issues/{signedIssueId}/close", {
        params: { path: { warehouseId: store.id, signedIssueId: what.signedIssueId } }, headers, body: { reason: what.reason },
      })).data),
    onSettled,
  });
  return { post, close };
}
