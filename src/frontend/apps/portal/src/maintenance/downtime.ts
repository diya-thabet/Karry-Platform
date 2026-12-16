import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { InstallationsReadPermission } from "./installed";
import { workOrdersKey, WorkOrdersReadPermission } from "./workOrders";

export type Downtime = components["schemas"]["DowntimeResponse"];
export type DowntimeInput = components["schemas"]["DowntimeInput"];
export type Kpis = components["schemas"]["KpiResponse"];

export const downtimeCauses = ["mechanical", "electrical", "operational", "weather", "no_material", "planned_maintenance"] as const;

const downtimeKey = (assetId: string) => ["maintenance", "downtime", assetId] as const;

/** A machine's downtime of the last 90 days, the server's default period. */
export function useDowntime(assetId: string) {
  const api = useApi();
  return useQuery({
    queryKey: downtimeKey(assetId),
    queryFn: async () => (await api.GET("/api/v1/maintenance/assets/{assetId}/downtime", { params: { path: { assetId } } })).data?.items ?? [],
  });
}

function useRefreshed(assetId: string, message: string, done?: () => void) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    await queryClient.invalidateQueries({ queryKey: downtimeKey(assetId) });
    toast({ status: "ok", title: t(message) });
    done?.();
  };
}

export function useRecordDowntime(assetId: string, done: () => void) {
  const api = useApi();
  const onSuccess = useRefreshed(assetId, "portal.downtime.recorded", done);
  return useMutation({ mutationFn: async (body: DowntimeInput) => (await api.POST("/api/v1/maintenance/downtime", { body })).data, onSuccess });
}

export function useCorrectCause(assetId: string) {
  const api = useApi();
  const onSuccess = useRefreshed(assetId, "portal.downtime.corrected");
  return useMutation({
    mutationFn: async ({ id, cause }: { id: string; cause: string }) =>
      (await api.PUT("/api/v1/maintenance/downtime/{downtimeId}/cause", { params: { path: { downtimeId: id } }, body: { cause } })).data,
    onSuccess,
  });
}

/** Availability, MTTR and MTBF of a type of machine over the last 30 days; nothing is asked until a type is chosen. */
export function useKpis(assetType: string, siteId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: ["maintenance", "kpis", assetType, siteId],
    queryFn: async () => (await api.GET("/api/v1/maintenance/kpis", { params: { query: { assetType, ...(siteId ? { siteId } : {}) } } })).data ?? null,
    enabled: assetType !== "" && can(InstallationsReadPermission),
  });
}

/** The work not yet done, by age, counted by the server (the list is capped). */
export function useWorkBacklog({ site }: { site: string }) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...workOrdersKey, "backlog", site],
    queryFn: async () => (await api.GET("/api/v1/maintenance/work-orders/backlog", { params: { query: site ? { siteId: site } : {} } })).data ?? null,
    enabled: can(WorkOrdersReadPermission),
  });
}
