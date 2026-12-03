import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type Ticket = components["schemas"]["TicketResponse"];

/** The scale tickets of one's sites (P3.4): weights, parties, the frozen price (masked for whom may not read prices). */
export const TicketsReadPermission = "weighbridge.tickets.read";
/** A ticket's PDF, issued on demand (ADR-0044 §5). */
export const TicketPdfPermission = "documents.scale-tickets.read";

export const ticketsKey = ["weighbridge", "tickets"] as const;
export const ticketKey = (id: string) => ["weighbridge", "tickets", id] as const;

/** Which tickets: a site's day (on the site's clock), and optionally one customer and one product. */
export interface TicketFilter { siteId: string; day: string; timeZone: string; customerId: string; productId: string }

/** The minutes a time zone's clock is ahead of UTC at an instant. */
function offsetMinutes(at: Date, timeZone: string): number {
  const parts = Object.fromEntries(new Intl.DateTimeFormat("en-US", {
    timeZone, hourCycle: "h23", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit",
  }).formatToParts(at).map((part) => [part.type, Number(part.value)]));
  const local = Date.UTC(parts.year ?? 0, (parts.month ?? 1) - 1, parts.day ?? 1, parts.hour ?? 0, parts.minute ?? 0, parts.second ?? 0);
  return Math.round((local - at.getTime()) / 60_000);
}

/** The instant a day (YYYY-MM-DD) starts on a time zone's clock; checked again at the guess, for a clock change that day. */
export function dayStart(day: string, timeZone: string): Date {
  const midnight = new Date(`${day}T00:00:00Z`).getTime();
  const guess = new Date(midnight - offsetMinutes(new Date(midnight), timeZone) * 60_000);
  return new Date(midnight - offsetMinutes(guess, timeZone) * 60_000);
}

/** A day's instants as the ticket list takes them: from its start (inclusive) to the next day's (exclusive). */
export function dayRange(day: string, timeZone: string): { from: string; to: string } {
  const next = new Date(new Date(`${day}T00:00:00Z`).getTime() + 86_400_000).toISOString().slice(0, 10);
  return { from: dayStart(day, timeZone).toISOString(), to: dayStart(next, timeZone).toISOString() };
}

/** The tickets of a site's day, newest first. */
export function useTickets(filter: TicketFilter) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...ticketsKey, filter],
    queryFn: async () => (await api.GET("/api/v1/weighbridge/tickets", {
      params: {
        query: {
          siteId: filter.siteId, ...dayRange(filter.day, filter.timeZone),
          ...(filter.customerId ? { customerId: filter.customerId } : {}), ...(filter.productId ? { productId: filter.productId } : {}),
        },
      },
    })).data?.items ?? [],
    enabled: can(TicketsReadPermission) && filter.siteId !== "",
  });
}

/** One ticket of the person's sites; null when it is not one (404). */
export function useTicket(ticketId: string) {
  const api = useApi();
  return useQuery({
    queryKey: ticketKey(ticketId),
    queryFn: async () => (await api.GET("/api/v1/weighbridge/tickets/{ticketId}", { params: { path: { ticketId } } })).data ?? null,
  });
}

/** A ticket's number as people say it: its number, or its provisional number until the server gave one. */
export const ticketNumber = (ticket: Pick<Ticket, "number" | "provisionalNumber">) =>
  ticket.number === null || ticket.number === undefined ? (ticket.provisionalNumber ?? "—") : String(ticket.number);

/**
 * The day's totals: how many tickets and their net in tonnes. A ticket whose reversal is effective weighs nothing, with
 * its reversal (ADR-0051 §3); it is still counted, as it was issued.
 */
export function dayTotals(tickets: Pick<Ticket, "id" | "tonnes">[], reversed: ReadonlySet<string> = new Set()): { count: number; tonnes: number } {
  return { count: tickets.length, tonnes: tickets.reduce((sum, ticket) => sum + (reversed.has(ticket.id) ? 0 : Number(ticket.tonnes)), 0) };
}
