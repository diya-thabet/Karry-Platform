import { useQueryClient } from "@tanstack/react-query";
import type { ApiClient, components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useApi } from "../app/api";
import { useVersionedSave } from "../app/versionedSave";
import { workOrderKey, workOrdersKey, type WorkOrder } from "./workOrders";

export type WorkReportInput = components["schemas"]["WorkReportInput"];
export type WorkCostsInput = components["schemas"]["WorkCostsInput"];

/** A form on a work order: what it would send (null while something is wrong), and the version it was filled from. */
interface Typed<B> { body: B | null; version: string | undefined; accept: (saved: WorkOrder) => void }

/** Where a form is sent, and what is said once it is saved. */
interface Place<B> { message: string; put: (api: ApiClient, call: { params: ReturnType<typeof paramsOf>; body: B }) => Promise<{ data?: WorkOrder }> }

const paramsOf = (order: WorkOrder, version: string) => ({ path: { workOrderId: order.id }, header: { "If-Match": version } });

/** Saves a form on the version it was filled from: what a mechanic reported meanwhile is never replaced unseen (H-C1). */
function useWorkOrderSave<B>(order: WorkOrder, { body, version, accept }: Typed<B>, { message, put }: Place<B>) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const toast = useToast();
  const refresh = async (current: WorkOrder) => {
    queryClient.setQueryData(workOrderKey(order.id), current);
    await queryClient.invalidateQueries({ queryKey: workOrdersKey });
  };
  return useVersionedSave<WorkOrder>({
    send: async (expected) => (body === null ? undefined : (await put(api, { params: paramsOf(order, expected ?? version ?? order.version), body })).data),
    latest: async () => (await api.GET("/api/v1/maintenance/work-orders/{workOrderId}", { params: { path: { workOrderId: order.id } } })).data,
    accept,
    onReloaded: refresh,
    onSaved: async (saved) => {
      await refresh(saved);
      toast({ status: "ok", title: t(message) });
    },
  });
}

/** What was done: the checklist lines, the hours and the parts (US-P4-MNT-08 AC2). */
export const useSaveReport = (order: WorkOrder, typed: Typed<WorkReportInput>) => useWorkOrderSave(order, typed, {
  message: "portal.workOrders.reportSaved",
  put: async (api, call) => await api.PUT("/api/v1/maintenance/work-orders/{workOrderId}/report", call),
});

/** What the work cost (US-P4-MNT-10). */
export const useSaveCosts = (order: WorkOrder, typed: Typed<WorkCostsInput>) => useWorkOrderSave(order, typed, {
  message: "portal.workOrders.costsSaved",
  put: async (api, call) => await api.PUT("/api/v1/maintenance/work-orders/{workOrderId}/costs", call),
});

/** An amount as typed, with up to three decimals; null when it is not one. */
export function amountText(text: string): number | null {
  const value = text.trim().replace(/\s/g, "").replace(",", ".");
  return /^\d{1,9}(\.\d{1,3})?$/.test(value) ? Number(value) : null;
}
