import type { components } from "@karry/api-client";
import { json, on, problem, testId, type Route } from "../http";
import type { FakeState } from "../state";

const issuesPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/issues$/;
const returnsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/returns$/;
const giveBackPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/issues\/([^/]+)\/returns$/;

/** Parts leaving a store and coming back. An answer to a key already seen is a replay: it posts nothing. */
export function stockIssueRoutes(s: FakeState): Route[] {
  const seen = (request: Request) => {
    const key = request.headers.get("Idempotency-Key") ?? "";
    const replay = s.issueKeys.includes(key);
    s.issueKeys.push(key);
    return replay;
  };
  const issues = on("GET", issuesPath, (_, [id = ""]) => json(200, { items: s.issues[id] ?? [] }));
  const returns = on("GET", returnsPath, (_, [id = ""]) => json(200, { items: s.returns[id] ?? [] }));
  const issue = on("POST", issuesPath, ({ request }) => (seen(request) ? json(200, {}) : json(201, { id: testId(950, 1) })));
  const giveBack = on("POST", giveBackPath, ({ request, body }, [id = "", issueId = ""]) => {
    const issued = s.issues[id]?.find((one) => one.id === issueId);
    if (!issued) {
      return problem(404, "inventory.issue_not_found");
    }

    if (!seen(request)) {
      const lines = ((body as components["schemas"]["StockReturnRequest"]).lines ?? []).map((line) => {
        const { itemId, itemCode, unit } = issued.lines[Number(line.line)] ?? { itemId: "", itemCode: "", unit: "pcs" };
        return { siteId: null, line: line.line ?? 0, itemId, itemCode, unit, quantity: Number(line.quantity), serials: line.serials ?? [] };
      });
      s.returns[id] = [{ siteId: null, id: testId(960, s.issueKeys.length), issueId, lines, currency: issued.currency, returnedAt: "2026-12-24T10:00:00Z" }, ...(s.returns[id] ?? [])];
    }

    return json(201, {});
  });
  return [issues, returns, issue, giveBack];
}
