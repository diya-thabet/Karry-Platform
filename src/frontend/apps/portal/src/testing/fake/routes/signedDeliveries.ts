import type { components } from "@karry/api-client";
import { json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";

const listPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/signed-deliveries$/;
const postPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/signed-deliveries\/([^/]+)\/post$/;
const closePath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/signed-deliveries\/([^/]+)\/close$/;
const settledAt = "2026-12-24T11:00:00Z";

/** Goods signed for on a tablet: priced or closed once, as the server does it. */
export function signedDeliveryRoutes(s: FakeState): Route[] {
  const settle = (store: string, id: string, values: object) => {
    const found = s.signedDeliveries[store]?.find((one) => one.id === id);
    if (found?.status !== "open") {
      return problem(409, "inventory.waiting_delivery_not_open");
    }

    Object.assign(found, { settledAt, samePaper: [], ...values });
    return json(200, found);
  };
  return [
    on("GET", listPath, (_, [store = ""]) => json(200, { items: s.signedDeliveries[store] ?? [] })),
    on("POST", postPath, (_, [store = "", id = ""]) => settle(store, id, { status: "posted", receiptId: "0192f0c1-0000-7000-8000-000000000e01" })),
    on("POST", closePath, ({ body }, [store = "", id = ""]) => settle(store, id, { status: "closed", closedFor: (body as components["schemas"]["RejectionRequest"]).reason })),
  ];
}
