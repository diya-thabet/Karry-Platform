import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";
import { FlagsReadPermission } from "./api";

export type Dashboard = components["schemas"]["Dashboard"];
export type Leaderboard = components["schemas"]["Leaderboard"];
export type DashboardDays = 30 | 90;

export const LeaderboardReadPermission = "integrity.leaderboard.read";

export function useDashboard(siteId: string, days: DashboardDays) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: ["integrity", "dashboard", { siteId, days }],
    queryFn: async () => (await api.GET("/api/v1/integrity/dashboard", { params: { query: { Days: days, ...(siteId ? { SiteId: siteId } : {}) } } })).data,
    enabled: can(FlagsReadPermission),
  });
}

/** The rankings name people: asked only with their own permission. */
export function useLeaderboards(days: DashboardDays) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: ["integrity", "leaderboard", { days }],
    queryFn: async () => (await api.GET("/api/v1/integrity/leaderboard", { params: { query: { days } } })).data?.boards ?? [],
    enabled: can(LeaderboardReadPermission),
  });
}

/** The days of the period, oldest first, ending today (UTC, as the server counts them). */
export function periodDays(days: DashboardDays, today: Date): string[] {
  const end = Date.UTC(today.getUTCFullYear(), today.getUTCMonth(), today.getUTCDate());
  return Array.from({ length: days }, (_, i) => new Date(end - (days - 1 - i) * 86_400_000).toISOString().slice(0, 10));
}
