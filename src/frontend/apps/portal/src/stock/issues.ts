import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "@karry/i18n";
import { useAccess, useApi } from "../app/api";
import { useMachines } from "../maintenance/machines";
import { useWorkOrders, workOrdersKey, type WorkOrder } from "../maintenance/workOrders";
import { StockReadPermission, type IssueInput, type ReturnLineInput } from "./api";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "./useKeptKey";

const issuesKey = (store: StoreRef) => ["inventory", "stores", store.id, "issues"] as const;
const returnsKey = (store: StoreRef) => ["inventory", "stores", store.id, "returns"] as const;

/** The parts that left the store, newest first as the API gives them. */
export function useIssues(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: issuesKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/issues", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** What came back of them, unused. */
export function useReturns(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: returnsKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/returns", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** What moves with the stock: the store's figures and papers, and what the work orders cost (told a moment later). */
function useMoved(store: StoreRef) {
  const queryClient = useQueryClient();
  return () => Promise.all([stockKey(store), issuesKey(store), returnsKey(store), workOrdersKey].map((queryKey) => queryClient.invalidateQueries({ queryKey })));
}

/** Issues parts, and takes unused ones back, each with a kept key of its own. */
export function useIssueMoves(store: StoreRef) {
  const api = useApi();
  const moved = useMoved(store);
  const issueKey = useKeptKey();
  const returnKey = useKeptKey();
  const issue = useMutation({
    mutationFn: async (body: IssueInput) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/issues", { params: { path: { warehouseId: store.id } }, headers: { "Idempotency-Key": issueKey.of(body) }, body })).data,
    onSuccess: async () => { issueKey.posted(); await moved(); },
  });
  const giveBack = useMutation({
    mutationFn: async (what: { issueId: string; lines: ReturnLineInput[] }) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/issues/{issueId}/returns", {
        params: { path: { warehouseId: store.id, issueId: what.issueId } }, headers: { "Idempotency-Key": returnKey.of(what) }, body: { lines: what.lines },
      })).data,
    onSuccess: async () => { returnKey.posted(); await moved(); },
  });
  return { issue, giveBack };
}

/** The states in which the server issues parts to a work order: approved, and not yet verified. */
const takesParts = new Set(["approved", "scheduled", "in_progress", "completed"]);

/** What parts are issued to, by name: the work orders and the machines the person may see. */
export function useIssueTargets() {
  const orders = useWorkOrders({ status: "", assetId: "" }).data ?? [];
  const machines = useMachines().data ?? [];
  const choice = (order: WorkOrder) => ({ value: order.id, label: `${order.number} — ${order.assetCode} — ${order.description}` });
  return {
    open: orders.filter((order) => takesParts.has(order.status)).map(choice),
    /** In any state: worn parts come in late. */
    orders: orders.map(choice),
    machines: machines.map((machine) => ({ value: machine.id, label: `${machine.code} ${machine.name}`.trim() })),
    orderOf: (id: string) => orders.find((order) => order.id === id)?.number,
    machineOf: (id: string) => machines.find((machine) => machine.id === id)?.code,
  };
}

/** The number of the work order, or the code of the machine; one the person may not see is only called what it is. */
export function useTargetName() {
  const { t } = useTranslation();
  const targets = useIssueTargets();
  return ({ workOrderId, assetId }: { workOrderId?: string | null; assetId: string }) =>
    workOrderId ? targets.orderOf(workOrderId) ?? t("portal.issues.for.order") : targets.machineOf(assetId) ?? t("portal.issues.for.machine");
}
