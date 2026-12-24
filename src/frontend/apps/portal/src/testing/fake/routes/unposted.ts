import type { components } from "@karry/api-client";
import { json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";

const listPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/unposted-issues$/;
const postPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/unposted-issues\/([^/]+)\/post$/;
const closePath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/unposted-issues\/([^/]+)\/close$/;
const settledAt = "2026-12-24T11:00:00Z";

/** Signed issues that wait, settled as the server does it: the first answer to a key, a refusal too, is given again for that key. */
export function unpostedRoutes(s: FakeState): Route[] {
  const answers = new Map<string, Response>();
  const once = (request: Request, answer: () => Response) => {
    const key = request.headers.get("Idempotency-Key") ?? "";
    const known = answers.get(key) ?? answer();
    answers.set(key, known);
    return known.clone();
  };
  const settle = (store: string, id: string, values: object) => {
    const found = s.unposted[store]?.find((one) => one.id === id);
    if (found?.status !== "open") {
      return problem(409, "inventory.unposted_issue_not_open");
    }

    Object.assign(found, { settledAt, ...values });
    return json(200, found);
  };
  return [
    on("GET", listPath, (_, [store = ""]) => json(200, { items: s.unposted[store] ?? [] })),
    on("POST", postPath, ({ request, body }, [store = "", id = ""]) => once(request, () => {
      if (s.unpostedShort.count > 0) {
        s.unpostedShort.count -= 1;
        return problem(409, "inventory.stock_short");
      }

      return settle(store, id, { status: "posted", corrections: (body as components["schemas"]["PostUnpostedRequest"]).corrections ?? [] });
    })),
    on("POST", closePath, ({ request, body }, [store = "", id = ""]) => once(request, () =>
      settle(store, id, { status: "closed", closedFor: (body as components["schemas"]["RejectionRequest"]).reason }))),
  ];
}
