import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useApi } from "../app/api";

export type Replacement = components["schemas"]["ReplacementOutlookItem"];

/** The parts to be replaced in the next 90 days, of a type and a site, or of all. */
export function useOutlook(filters: { type: string; site: string }) {
  const api = useApi();
  return useQuery({
    queryKey: ["maintenance", "outlook", filters.type, filters.site],
    queryFn: async () => (await api.GET("/api/v1/maintenance/replacement-outlook", {
      params: { query: { ...(filters.type ? { assetType: filters.type } : {}), ...(filters.site ? { siteId: filters.site } : {}) } },
    })).data ?? null,
    enabled: filters.type !== "",
  });
}

export const horizonDays = 90;

/** How far along the 90 days a day falls, from 0 to 1. */
export function along(today: string, day: string): number {
  const days = (Date.parse(`${day}T00:00:00Z`) - Date.parse(`${today}T00:00:00Z`)) / 86_400_000;
  return Math.max(0, Math.min(1, days / horizonDays));
}
