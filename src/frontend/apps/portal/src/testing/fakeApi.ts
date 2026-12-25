import { createApiClient, type ApiClient } from "@karry/api-client";
import { elsewhere } from "./fake/elsewhere";
import { answer, problem, type Ctx } from "./fake/http";
import { assetsRoutes } from "./fake/routes/assets";
import { auditRoutes } from "./fake/routes/audit";
import { billingRoutes } from "./fake/routes/billing";
import { fieldopsRoutes } from "./fake/routes/fieldops";
import { identityRoutes } from "./fake/routes/identity";
import { importsRoutes } from "./fake/routes/imports";
import { integrityRoutes } from "./fake/routes/integrity";
import { maintenanceRoutes } from "./fake/routes/maintenance";
import { materialsRoutes } from "./fake/routes/materials";
import { notificationsRoutes } from "./fake/routes/notifications";
import { organizationRoutes } from "./fake/routes/organization";
import { salesRoutes } from "./fake/routes/sales";
import { sessionRoutes } from "./fake/routes/session";
import { stockRoutes } from "./fake/routes/stock";
import { binMoveRoutes } from "./fake/routes/binMoves";
import { stockAdjustmentRoutes } from "./fake/routes/stockAdjustments";
import { stockIssueRoutes } from "./fake/routes/stockIssues";
import { signedDeliveryRoutes } from "./fake/routes/signedDeliveries";
import { transferRoutes } from "./fake/routes/transfers";
import { unpostedRoutes } from "./fake/routes/unposted";
import { stockItemRoutes } from "./fake/routes/stockItems";
import { stockLedgerRoutes } from "./fake/routes/stockLedger";
import { tenancyRoutes } from "./fake/routes/tenancy";
import { verificationRoutes } from "./fake/routes/verification";
import { orderRoutes } from "./fake/routes/orders";
import { reversalRoutes } from "./fake/routes/reversals";
import { weighbridgeRoutes } from "./fake/routes/weighbridge";
import { fuelRoutes } from "./fake/routes/fuel";
import { reportRoutes } from "./fake/routes/reports";
import { exportRoutes } from "./fake/routes/exports";
import { feedbackRoutes } from "./fake/routes/feedback";
import { messageRoutes } from "./fake/routes/messages";
import { createState } from "./fake/state";
import type { FakeApiOptions, ReviewItem, ShiftEntry } from "./fake/types";

export * from "./fake/factories";
export type { FakeApiOptions, NumberBlock, Sent } from "./fake/types";

/** The query a call came with, when it had one. */
function queryOf(url: URL): { query?: string } {
  return url.search ? { query: url.search } : {};
}

/**
 * The Karry API as the portal's tests meet it: one route module per API module (`fake/routes`), over one state per
 * test (`fake/state`). A call is answered in this order: a support visit's checks, what every page reads at sign-in,
 * then (recorded in `sent`) the switches of the test (a failure, refused writes, a step-up), then the modules' routes.
 */
export function fakeApi(options: FakeApiOptions) {
  const s = createState(options);
  const { sent, reviewItems, entries, supportSessions, supportCalls, requested } = s;
  const early = sessionRoutes(s, options);
  // Identity last: its routes answer any other path as unknown.
  const routes = [
    ...exportRoutes(options), ...feedbackRoutes(), ...tenancyRoutes(s, options), ...billingRoutes(s), ...organizationRoutes(s, options), ...verificationRoutes(s), ...fieldopsRoutes(s),
    ...messageRoutes(options), ...notificationsRoutes(s, options), ...integrityRoutes(s), ...materialsRoutes(s), ...stockRoutes(s), ...stockItemRoutes(s), ...stockLedgerRoutes(s), ...stockIssueRoutes(s), ...unpostedRoutes(s), ...signedDeliveryRoutes(s), ...transferRoutes(s), ...stockAdjustmentRoutes(s), ...binMoveRoutes(s), ...maintenanceRoutes(s), ...salesRoutes(s, options), ...weighbridgeRoutes(s), ...reversalRoutes(s), ...orderRoutes(s), ...fuelRoutes(s),
    ...importsRoutes(s, options), ...reportRoutes(options), ...auditRoutes(s, options), ...assetsRoutes(s), ...identityRoutes(s, options),
  ];

  /** A support visit (ADR-0029 §4): the named session must be running; then reads only. */
  const supportVisitRefusal = (request: Request, url: URL): Response | null => {
    const named = request.headers.get("Karry-Support-Session");
    supportCalls.push({ method: request.method, path: url.pathname, header: named });
    if (named === null) {
      return null;
    }

    const visited = supportSessions.find((session) => named === `${session.tenantId}.${session.id}`);
    if (!visited?.active) {
      return problem(403, "support.session_invalid");
    }

    return ["GET", "HEAD"].includes(request.method) ? null : problem(403, "support.read_only");
  };

  /** The test's switches: every call fails, writes are refused, or a write needs a step-up. */
  const testSwitch = (request: Request): Response | null => {
    if (options.failWith) {
      return problem(options.failWith.status, options.failWith.code);
    }

    if (request.method !== "GET" && options.refuseWrites) {
      return problem(options.refuseWrites.status, options.refuseWrites.code);
    }

    return request.method !== "GET" && options.needsStepUp?.() === true ? problem(401, "auth.step_up_required") : null;
  };

  const fetch = async (input: Request | URL | string, init?: RequestInit): Promise<Response> => {
    const request = input instanceof Request ? input : new Request(input, init);
    const url = new URL(request.url);
    requested.push(url.pathname);
    const refused = supportVisitRefusal(request, url);
    if (refused) {
      return refused;
    }

    const path = url.pathname.replace("/api/v1/identity", "");
    const ctx: Ctx = { request, url, method: request.method, path, body: null, ifMatch: request.headers.get("If-Match") };
    const signIn = answer(early, ctx);
    if (signIn) {
      return signIn;
    }

    const isJson = request.headers.get("Content-Type")?.includes("json") ?? false;
    ctx.body = ["POST", "PUT"].includes(request.method) && isJson ? await request.clone().json().catch(() => null) : null;
    sent.push({ method: request.method, path, body: ctx.body, ...queryOf(ctx.url) });
    return testSwitch(request) ?? answer(routes, ctx) ?? problem(404, "test.unknown_route");
  };

  const client: ApiClient = createApiClient({ baseUrl: "http://api.test", getAccessToken: () => "test-token", fetch });
  return {
    client,
    sent,
    /** Calls of the audit API with their query (filters, cursor). */
    auditCalls: s.auditCalls,
    /** Searches of shift entries with their query (the history's period, the export's pages). */
    entryCalls: s.entryCalls,
    /** Shift reports issued, with their query (site, date, shift, language). */
    shiftReportCalls: s.shiftReportCalls,
    /** The `Idempotency-Key` of every receipt posted, in order. */
    receiptKeys: s.receiptKeys,
    /** The `Idempotency-Key` of every issue and return posted, in order. */
    issueKeys: s.issueKeys,
    /** Every path asked, in order (reads included). */
    requested,
    /** Every ask of the review queue with its query and `If-None-Match`. */
    queueCalls: s.queueCalls,
    /** Every decision on a review item: approve, reject, correct or second-approve, with its `If-Match` and body. */
    decisions: s.decisions,
    /** Every step of a gap settlement: settle, settlement/approve or settlement/decline, with its `If-Match` and body. */
    settlements: s.settlements,
    /** Every call with its `Karry-Support-Session` header (null without one). */
    supportCalls,
    /** Someone else saves a record meanwhile (a new version): the open form or panel is now out of date (H-C1). */
    elsewhere: elsewhere(s),
    /** An entry ends on a tablet and syncs: its review item joins the queue. */
    addReviewItem: (item: ReviewItem, entry?: ShiftEntry) => {
      reviewItems.push(item);
      if (entry) {
        entries.push(entry);
      }
    },
    /** The company ends a session (Settings › Support access): its next call is refused. */
    endSupport: (sessionId: string) => {
      const index = supportSessions.findIndex((session) => session.id === sessionId);
      const found = supportSessions[index];
      if (found) {
        supportSessions[index] = { ...found, active: false, endedAt: new Date().toISOString() };
      }
    },
    /** Every call sent, reads included. */
    requests: () => [...sent],
    /** Changes sent (a conversion is a POST but stores nothing). */
    writes: () => sent.filter((call) => call.method !== "GET" && !call.path.endsWith("/conversions")),
  };
}
