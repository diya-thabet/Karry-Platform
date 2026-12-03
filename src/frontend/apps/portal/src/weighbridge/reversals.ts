import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import type { Status } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { TicketsReadPermission, ticketsKey } from "./tickets";

export type Reversal = components["schemas"]["ReversalResponse"];

/** Countersign or decline a ticket's reversal (ADR-0051 §2): Controller and Tenant Admin, after a recent sign-in. */
export const ReversalsCountersignPermission = "weighbridge.reversals.countersign";

export const reversalsKey = ["weighbridge", "reversals"] as const;

/** How a reversal's state shows: waiting, reversed (the ticket no longer counts), declined (it stands). */
export const reversalChip: Record<string, Status> = { pending: "pending", effective: "error", declined: "ok" };

/** Which reversals: of a site, of a ticket, in a status (all optional). */
export interface ReversalFilter { siteId?: string; ticketId?: string; status?: "pending" | "effective" | "declined" }

/** The reversals the filter asks for, of the person's sites, newest first. */
export function useReversals(filter: ReversalFilter, enabled = true) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...reversalsKey, filter],
    queryFn: async () => (await api.GET("/api/v1/weighbridge/reversals", { params: { query: filter } })).data?.items ?? [],
    enabled: enabled && can(TicketsReadPermission),
  });
}

/** The tickets an effective reversal cancels: they weigh nothing in a total (ADR-0051 §3). */
export const reversedTickets = (reversals: Pick<Reversal, "ticketId" | "status">[]) =>
  new Set(reversals.filter((r) => r.status === "effective").map((r) => r.ticketId));

/** What a controller decides: countersign, or decline with a reason. */
export type Decision = { action: "countersign" } | { action: "decline"; reason: string };

/**
 * A controller's decision on the version read (If-Match), after a recent sign-in; the reversals and tickets read again
 * after it, since the ticket's totals change with it.
 */
export function useDecision(reversal: Reversal) {
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (decision: Decision) => withStepUp(async () => {
      const call = { params: { path: { reversalId: reversal.id }, header: { "If-Match": reversal.version } } };
      return decision.action === "countersign"
        ? (await api.POST("/api/v1/weighbridge/reversals/{reversalId}/countersign", call)).data
        : (await api.POST("/api/v1/weighbridge/reversals/{reversalId}/decline", { ...call, body: { reason: decision.reason.trim() } })).data;
    }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: reversalsKey });
      await queryClient.invalidateQueries({ queryKey: ticketsKey });
    },
  });
}
