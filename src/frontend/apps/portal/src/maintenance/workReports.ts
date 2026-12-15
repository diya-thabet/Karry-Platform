import { useMutation, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useApi } from "../app/api";
import type { WorkOrder } from "./workOrders";

export type WorkReportInput = components["schemas"]["WorkReportInput"];
export type WorkCostsInput = components["schemas"]["WorkCostsInput"];

const workOrdersKey = ["maintenance", "work-orders"] as const;

/** Refreshes the work orders and says what was saved. */
function useSaved(message: string) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    await queryClient.invalidateQueries({ queryKey: workOrdersKey });
    toast({ status: "ok", title: t(message) });
  };
}

/** What was done: the checklist lines, the hours and the parts (US-P4-MNT-08 AC2). */
export function useSaveReport(order: WorkOrder) {
  const api = useApi();
  const onSuccess = useSaved("portal.workOrders.reportSaved");
  return useMutation({
    mutationFn: async (body: WorkReportInput) =>
      (await api.PUT("/api/v1/maintenance/work-orders/{workOrderId}/report", { params: { path: { workOrderId: order.id } }, body })).data,
    onSuccess,
  });
}

/** What the work cost (US-P4-MNT-10). */
export function useSaveCosts(order: WorkOrder) {
  const api = useApi();
  const onSuccess = useSaved("portal.workOrders.costsSaved");
  return useMutation({
    mutationFn: async (body: WorkCostsInput) =>
      (await api.PUT("/api/v1/maintenance/work-orders/{workOrderId}/costs", { params: { path: { workOrderId: order.id } }, body })).data,
    onSuccess,
  });
}

/** An amount as typed, with up to three decimals; null when it is not one. */
export function amountText(text: string): number | null {
  const value = text.trim().replace(/\s/g, "").replace(",", ".");
  return /^\d{1,9}(\.\d{1,3})?$/.test(value) ? Number(value) : null;
}
