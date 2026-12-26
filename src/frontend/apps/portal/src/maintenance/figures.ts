import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";
import { InstallationsReadPermission } from "./installed";
import { workOrdersKey, WorkOrdersReadPermission } from "./workOrders";

export type Kpis = components["schemas"]["KpiResponse"];

export const kpisKey = ["maintenance", "kpis"] as const;

/** Availability, MTTR and MTBF of a type of machine over the last 30 days; nothing is asked until a type is chosen. */
export function useKpis(assetType: string, siteId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...kpisKey, assetType, siteId],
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
