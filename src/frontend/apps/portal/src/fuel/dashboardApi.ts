import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";
import { StoragesReadPermission } from "./api";

export type FuelDashboard = components["schemas"]["FuelDashboard"];
export type IntervalPoint = components["schemas"]["IntervalPoint"];
export type HeatCell = components["schemas"]["HeatCell"];
export type TankMonth = components["schemas"]["TankMonth"];

export const dashboardPeriods = [30, 90, 365] as const;

/** The days from the first to the last of a period ending today (UTC), oldest first. */
export function lastDays(count: number, today: Date): string[] {
  const end = Date.UTC(today.getUTCFullYear(), today.getUTCMonth(), today.getUTCDate());
  return Array.from({ length: count }, (_, i) => new Date(end - (count - 1 - i) * 86_400_000).toISOString().slice(0, 10));
}

export function useFuelDashboard(siteId: string, days: number) {
  const api = useApi();
  const { can } = useAccess();
  const period = lastDays(days, new Date());
  const [from = "", to = ""] = [period[0], period.at(-1)];
  return useQuery({
    queryKey: ["fuel", "dashboard", { siteId, from, to }],
    queryFn: async () => (await api.GET("/api/v1/fuel/dashboard", { params: { query: { SiteId: siteId, From: from, To: to } } })).data,
    enabled: can(StoragesReadPermission) && siteId !== "",
  });
}
