import type { SalesOrder } from "../types";
import { json, matches, on, problem, stale, testId, versioned, type Route } from "../http";
import type { FakeState } from "../state";

const base = "^/api/v1/sales/orders";

type OrderBody = Partial<Pick<SalesOrder, "customerId" | "siteId" | "productId" | "quantity" | "deliverFrom" | "deliverTo" | "reference">>;

/** Open covers in progress, as the API's stored status does. */
const storedStatus = (order: SalesOrder) => (order.status === "in_progress" ? "open" : order.status);

const orderMatches = (url: URL) => (o: SalesOrder) =>
  matches(url.searchParams.get("siteId"), o.siteId) && matches(url.searchParams.get("customerId"), o.customerId) && matches(url.searchParams.get("status"), storedStatus(o));

/** The API's checks on the terms that the portal can get wrong: a quantity and a window. */
function termsProblem(body: OrderBody): Response | null {
  if (!(Number(body.quantity) > 0)) {
    return problem(400, "sales.order_quantity_invalid");
  }

  return (body.deliverTo ?? "") < (body.deliverFrom ?? "") ? problem(400, "sales.order_window_invalid") : null;
}

const isOpen = (order: SalesOrder) => storedStatus(order) === "open";

/** What a person's decision makes of an open order, or the problem the API answers. */
function closing(action: string, body: unknown): Partial<SalesOrder> | Response {
  if (action === "fulfil") {
    return { status: "fulfilled" };
  }

  const reason = ((body as { reason?: string | null }).reason ?? "").trim();
  return reason === "" ? problem(400, "sales.order_reason_invalid") : { status: "cancelled", cancelReason: reason };
}

/** An order as the API writes it: open, nothing delivered, in the customer's basis. */
function newOrder(s: FakeState, sent: OrderBody): SalesOrder {
  return {
    id: testId(0xc000, s.orders.length + 1), customerId: sent.customerId ?? "", siteId: sent.siteId ?? "", productId: sent.productId ?? "",
    quantity: sent.quantity ?? 0, unit: s.customers.find((c) => c.id === sent.customerId)?.basis ?? "t", deliverFrom: sent.deliverFrom ?? "",
    deliverTo: sent.deliverTo ?? "", reference: sent.reference ?? null, status: "open", cancelReason: null, delivered: 0, tickets: 0,
    overTolerance: false, createdAt: "2026-12-03T08:00:00Z", changedAt: "2026-12-03T08:00:00Z", version: '"1"',
  };
}

/** Why a change is refused: the order is closed, or the new terms are wrong. */
const changeProblem = (found: SalesOrder, sent: OrderBody) => (isOpen(found) ? termsProblem(sent) : problem(409, "sales.order_closed"));

/** Sales orders (P3.6, ADR-0051 §5): listed, written, changed on the version read (If-Match), fulfilled or cancelled once; the tolerance. */
export function orderRoutes(s: FakeState): Route[] {
  const orders = versioned(s.orders, "sales.order_not_found");
  return [
    on("GET", new RegExp(`${base}$`), ({ url }) => json(200, { items: s.orders.filter(orderMatches(url)) })),
    on("POST", new RegExp(`${base}$`), ({ body }) => {
      const sent = body as OrderBody;
      return termsProblem(sent) ?? orders.add(newOrder(s, sent));
    }),
    on("PUT", new RegExp(`${base}/([^/]+)$`), ({ body, ifMatch }, [id = ""]) => orders.with(id, (found, save) => {
      if (stale(ifMatch, found)) {
        return problem(409, "request.version_conflict");
      }

      return changeProblem(found, body as OrderBody) ?? save({ ...found, ...(body as OrderBody) });
    })),
    on("POST", new RegExp(`${base}/([^/]+)/(fulfil|cancel)$`), ({ body }, [id = "", action = ""]) => orders.with(id, (found, save) => {
      const change = isOpen(found) ? closing(action, body) : problem(409, "sales.order_closed");
      return change instanceof Response ? change : save({ ...found, ...change });
    })),
    on("GET", /^\/api\/v1\/sales\/settings$/, () => json(200, s.salesSettings)),
    on("PUT", /^\/api\/v1\/sales\/settings\/order-tolerance$/, ({ body }) => {
      const percent = Number((body as { orderTolerancePercent?: number | string | null }).orderTolerancePercent);
      if (!(percent >= 0 && percent <= 100)) {
        return problem(400, "sales.order_tolerance_invalid");
      }

      s.salesSettings = { orderTolerancePercent: percent };
      return json(200, s.salesSettings);
    }),
  ];
}
