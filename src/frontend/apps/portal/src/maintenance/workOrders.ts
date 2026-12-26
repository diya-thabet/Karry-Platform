import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { useKeptKey } from "../app/useKeptKey";

export type WorkOrder = components["schemas"]["WorkOrderResponse"];
export type RequestWorkInput = components["schemas"]["RequestWorkInput"];
export type WorkStepInput = components["schemas"]["WorkStepInput"];

export const WorkOrdersReadPermission = "maintenance.workorders.read";
export const WorkOrdersRequestPermission = "maintenance.workorders.request";
export const WorkOrdersManagePermission = "maintenance.workorders.manage";
export const WorkOrdersWorkPermission = "maintenance.workorders.work";
export const WorkOrdersVerifyPermission = "maintenance.workorders.verify";

export const workOrderStatuses = ["requested", "approved", "scheduled", "in_progress", "completed", "verified", "closed", "cancelled"] as const;
export const workOrderTypes = ["preventive", "corrective", "inspection", "replacement"] as const;
export const workOrderPriorities = ["low", "normal", "high", "urgent"] as const;

export type WorkAction = "approve" | "schedule" | "start" | "complete" | "verify" | "rework" | "close" | "cancel";

/** What a step asks of the person beyond pressing it. */
export type WorkAsk = "reason" | "plan" | "replacement" | null;

interface Step { action: WorkAction; permission: string; ask: WorkAsk }

const approve: Step = { action: "approve", permission: WorkOrdersManagePermission, ask: null };
const schedule: Step = { action: "schedule", permission: WorkOrdersManagePermission, ask: "plan" };
const cancel: Step = { action: "cancel", permission: WorkOrdersManagePermission, ask: "reason" };

/** The steps each state offers, in the order they are shown. */
const stepsOf: Record<string, readonly Step[]> = {
  requested: [approve, cancel],
  approved: [schedule, cancel],
  scheduled: [{ action: "start", permission: WorkOrdersWorkPermission, ask: null }, schedule, cancel],
  in_progress: [{ action: "complete", permission: WorkOrdersWorkPermission, ask: null }],
  completed: [{ action: "verify", permission: WorkOrdersVerifyPermission, ask: null }, { action: "rework", permission: WorkOrdersVerifyPermission, ask: "reason" }],
  verified: [{ action: "close", permission: WorkOrdersManagePermission, ask: null }],
};

/** The steps of the work order the caller has the right for (the server decides on the site and on who is planned). */
export function useSteps(order: WorkOrder): readonly Step[] {
  const { can } = useAccess();
  // Verifying a replacement also records the part taken off and the one put on: the verifier reads the meters first.
  const own = (step: Step): Step => (step.action === "verify" && order.replacement ? { ...step, ask: "replacement" } : step);
  return (stepsOf[order.status] ?? []).filter((step) => can(step.permission)).map(own);
}

/** "2026-12-20T08:00" as typed in the browser's local time → an instant, which may be ahead: work is planned; or null. */
export function plannedInstant(value: string): string | null {
  const date = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(value) ? new Date(value) : null;
  return date === null || Number.isNaN(date.getTime()) ? null : date.toISOString();
}

export const workOrdersKey = ["maintenance", "work-orders"] as const;
export const workOrderKey = (id: string) => [...workOrdersKey, id] as const;

/** The newest work orders of one's sites; `more` when there are older ones the list leaves out. */
export function useWorkOrders(filter: { status: string; assetId: string }) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...workOrdersKey, filter],
    queryFn: async () => (await api.GET("/api/v1/maintenance/work-orders", {
      params: { query: { ...(filter.status ? { status: filter.status } : {}), ...(filter.assetId ? { assetId: filter.assetId } : {}) } },
    })).data ?? { items: [], more: false },
    enabled: can(WorkOrdersReadPermission),
  });
}

export function useWorkOrder(id: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: workOrderKey(id),
    queryFn: async () => (await api.GET("/api/v1/maintenance/work-orders/{workOrderId}", { params: { path: { workOrderId: id } } })).data ?? null,
    enabled: can(WorkOrdersReadPermission),
  });
}

/** The mechanics a work order is planned for, by name, and for a planner those it may be planned for. */
export function useMechanics(workOrderId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...workOrdersKey, workOrderId, "mechanics"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/work-orders/{workOrderId}/mechanics", { params: { path: { workOrderId } } })).data ?? { planned: [], candidates: [] },
    enabled: can(WorkOrdersReadPermission),
  });
}

/** Refreshes the work orders and says what was done. */
function useRefreshed(message: string, done?: (order: WorkOrder) => void) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async (order: WorkOrder | undefined) => {
    await queryClient.invalidateQueries({ queryKey: workOrdersKey });
    toast({ status: "ok", title: t(message, { number: order?.number ?? "" }) });
    if (order) {
      done?.(order);
    }
  };
}

export function useRequestWork(done: (order: WorkOrder) => void) {
  const api = useApi();
  const key = useKeptKey();
  const onSuccess = useRefreshed("portal.workOrders.requested", done);
  return useMutation({
    mutationFn: (body: RequestWorkInput) => key.send(body, async (headers) => (await api.POST("/api/v1/maintenance/work-orders", { headers, body })).data),
    onSuccess,
  });
}

export function useWorkAction(order: WorkOrder, done?: () => void) {
  const api = useApi();
  const onSuccess = useRefreshed("portal.workOrders.updated", done);
  return useMutation({
    mutationFn: async (body: WorkStepInput) =>
      (await api.POST("/api/v1/maintenance/work-orders/{workOrderId}/actions", { params: { path: { workOrderId: order.id } }, body })).data,
    onSuccess,
  });
}
