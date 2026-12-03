import type { TicketReversal } from "../types";
import { json, matches, on, problem, stale, versioned, type Route } from "../http";
import type { FakeState } from "../state";

const base = "^/api/v1/weighbridge/reversals";

/** A reversal's filters as the API applies them: site, ticket, status. */
const reversalMatches = (url: URL) => (r: TicketReversal) =>
  matches(url.searchParams.get("siteId"), r.siteId) && matches(url.searchParams.get("ticketId"), r.ticketId) && matches(url.searchParams.get("status"), r.status);

/** What a decision makes of a pending reversal, or the problem the API answers. */
function decided(action: string, body: unknown): Partial<TicketReversal> | Response {
  if (action === "countersign") {
    return { status: "effective", decidedBy: "controller-1", decidedAt: "2026-12-03T10:00:00Z" };
  }

  const reason = ((body as { reason?: string | null }).reason ?? "").trim();
  return reason === ""
    ? problem(400, "weighbridge.reversal_reason_invalid")
    : { status: "declined", decidedBy: "controller-1", decidedAt: "2026-12-03T10:00:00Z", declineReason: reason };
}

/** Ticket reversals (P3.6, ADR-0051): read, then countersigned or declined once, on the version read (If-Match). */
export function reversalRoutes(s: FakeState): Route[] {
  return [
    on("GET", new RegExp(`${base}$`), ({ url }) => json(200, { items: s.reversals.filter(reversalMatches(url)) })),
    on("GET", new RegExp(`${base}/([^/]+)$`), (_, [id = ""]) => {
      const found = s.reversals.find((r) => r.id === id);
      return found ? json(200, found) : problem(404, "weighbridge.reversal_not_found");
    }),
    on("POST", new RegExp(`${base}/([^/]+)/(countersign|decline)$`), ({ body, ifMatch }, [id = "", action = ""]) =>
      versioned(s.reversals, "weighbridge.reversal_not_found").with(id, (found, save) => {
        if (stale(ifMatch, found)) {
          return problem(409, "request.version_conflict");
        }

        if (found.status !== "pending") {
          return problem(409, "weighbridge.reversal_decided");
        }

        const change = decided(action, body);
        return change instanceof Response ? change : save({ ...found, ...change });
      })),
  ];
}
