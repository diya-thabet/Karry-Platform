import type { Customer, CustomerInput, PriceListInput, ProductInput } from "../types";
import { json, matches, on, problem, query, stale, testId, versioned, type Route } from "../http";
import { customer, priceList, product } from "../factories";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const base = "^\\/api\\/v1\\/sales";
const customersPath = new RegExp(`${base}\\/customers$`);
const productsPath = new RegExp(`${base}\\/products$`);
const priceListsPath = new RegExp(`${base}\\/price-lists$`);

const customersOf = (s: FakeState) => versioned(s.customers, "sales.customer_not_found");
const productsOf = (s: FakeState) => versioned(s.products, "sales.product_not_found");

/** A customer's details as the API takes them; the credit limit given as nothing keeps the one held. */
function customerDetails(input: CustomerInput, held: Customer["creditLimit"] = null): Partial<Customer> {
  const limit = input.creditLimit;
  const creditLimit = limit?.amount ? { amount: Number(limit.amount), currency: limit.currency ?? "EUR" } : null;
  return {
    legalName: input.legalName ?? "", taxId: input.taxId ?? null, paymentTermsDays: input.paymentTermsDays ?? 30, basis: input.basis ?? "t",
    addresses: input.addresses ?? [], contacts: input.contacts ?? [], allowedSiteIds: input.allowedSiteIds ?? [], creditLimit: limit ? creditLimit : held,
  };
}

/** Customers by status and a search on code, name or tax ID. */
const listCustomers = (s: FakeState) => on("GET", customersPath, ({ url }) => {
  const status = query(url, "status");
  const search = (url.searchParams.get("search") ?? "").toLowerCase();
  const found = (c: Customer) => `${c.code} ${c.legalName} ${c.taxId ?? ""}`.toLowerCase().includes(search);
  return json(200, { items: s.customers.filter((c) => matches(status, c.status) && found(c)) });
});

const createCustomer = (s: FakeState) => on("POST", customersPath, ({ body }) => {
  const input = body as CustomerInput;
  return customersOf(s).add(customer({ ...customerDetails(input), id: testId(7000, s.customers.length + 1), code: (input.code ?? "").toUpperCase() }));
});

const customerRoute = (s: FakeState) => on("*", new RegExp(`${base}\\/customers\\/([^/]+)$`), ({ method, body, ifMatch }, [id = ""]) =>
  customersOf(s).with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, ...customerDetails(body as CustomerInput, found.creditLimit ?? null) });
  }));

const blockCustomer = (s: FakeState) => on("POST", new RegExp(`${base}\\/customers\\/([^/]+)\\/(block|unblock)$`), ({ body }, [id = "", action]) =>
  customersOf(s).with(id, (found, save) => save(action === "block"
    ? { ...found, status: "blocked", blockedReason: (body as { reason: string }).reason }
    : { ...found, status: "active", blockedReason: null })));

const listProducts = (s: FakeState) => on("GET", productsPath, ({ url }) => {
  const all = url.searchParams.get("includeArchived") === "true";
  return json(200, { items: s.products.filter((p) => all || p.status === "active") });
});

const createProduct = (s: FakeState) => on("POST", productsPath, ({ body }) => {
  const input = body as ProductInput;
  const created = { id: testId(8000, s.products.length + 1), code: (input.code ?? "").toUpperCase(), name: input.name ?? "", materialId: input.materialId ?? "" };
  return productsOf(s).add(product({ ...created, saleUnit: input.saleUnit ?? "t" }));
});

const productRoute = (s: FakeState) => on("*", new RegExp(`${base}\\/products\\/([^/]+)$`), ({ method, body, ifMatch }, [id = ""]) =>
  productsOf(s).with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    const input = body as ProductInput;
    const changed = { name: input.name ?? "", materialId: input.materialId ?? found.materialId, saleUnit: input.saleUnit ?? found.saleUnit };
    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, ...changed });
  }));

const archiveProduct = (s: FakeState) => on("POST", new RegExp(`${base}\\/products\\/([^/]+)\\/(archive|restore)$`), (_, [id = "", action]) =>
  productsOf(s).with(id, (found, save) => save({ ...found, status: action === "archive" ? "archived" : "active" })));

const listPriceLists = (s: FakeState) => on("GET", priceListsPath, ({ url }) => {
  const siteId = query(url, "siteId");
  return json(200, { items: s.priceLists.filter((l) => matches(siteId, l.siteId)) });
});

const createPriceList = (s: FakeState) => on("POST", priceListsPath, ({ body }) => {
  const input = body as PriceListInput;
  const lines = (input.lines ?? []).map((l) => ({ productId: l.productId ?? "", unitPrice: Number(l.unitPrice) }));
  const created = { id: testId(9000, s.priceLists.length + 1), siteId: input.siteId ?? "", customerId: input.customerId ?? null, lines };
  return versioned(s.priceLists, "").add(priceList({ ...created, currency: input.currency ?? "EUR", effectiveFrom: input.effectiveFrom ?? "2026-12-01", inForce: false }));
});

const priceListRoute = (s: FakeState) => on("*", new RegExp(`${base}\\/price-lists\\/([^/]+)(?:\\/(withdraw))?$`), (_, [id = "", action]) =>
  versioned(s.priceLists, "sales.price_list_not_found").with(id, (found, save) => (action === "withdraw" ? save({ ...found, status: "withdrawn" }) : json(200, found))));

/** The price on a date as the test gave it per product, or none. */
const price = (options: FakeApiOptions) => on("GET", new RegExp(`${base}\\/prices$`), ({ url }) => {
  const quote = options.quotes?.[url.searchParams.get("productId") ?? ""];
  return quote ? json(200, quote) : problem(404, "sales.no_price");
});

/** Sales (P3.1): customers, products, price list versions and the price on a date. */
export function salesRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  return [
    ...[listCustomers, createCustomer, blockCustomer, customerRoute, listProducts, createProduct, archiveProduct, productRoute].map((route) => route(s)),
    ...[listPriceLists, createPriceList, priceListRoute].map((route) => route(s)),
    price(options),
  ];
}
