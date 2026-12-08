import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";
import type { Reversal } from "./reversals";
import { TicketsReadPermission, type Ticket } from "./tickets";

export type DayClose = components["schemas"]["DayCloseResponse"];

/** The close of a site's day; null while the day is open. */
export function useDayClose(siteId: string, day: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: ["weighbridge", "daily-close", siteId, day],
    queryFn: async () => (await api.GET("/api/v1/weighbridge/daily-closes", { params: { query: { siteId, day } } })).data?.close ?? null,
    enabled: can(TicketsReadPermission) && siteId !== "" && day !== "",
  });
}

/**
 * What came after a day's close (ADR-0051 §6), listed beside it and never inside it: the day's tickets that reached the
 * server later (`AFTER_CLOSE`), and the reversals of the day's tickets that took effect after it was signed.
 */
export function sinceClose(close: Pick<DayClose, "closedAt">, tickets: Ticket[], reversals: Reversal[]): { late: Ticket[]; reversed: Ticket[] } {
  const closed = Date.parse(close.closedAt);
  const reversedSince = new Set(reversals
    .filter((r) => r.status === "effective")
    .filter((r) => Date.parse(r.decidedAt ?? "") > closed)
    .map((r) => r.ticketId));
  return {
    late: tickets.filter((ticket) => ticket.flags.includes("AFTER_CLOSE")),
    reversed: tickets.filter((ticket) => reversedSince.has(ticket.id)),
  };
}
