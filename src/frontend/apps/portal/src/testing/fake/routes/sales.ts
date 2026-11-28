import type { Customer, CustomerInput, PriceListInput, ProductInput } from "../types";
import { json, matches, on, problem, query, stale, testId, versioned, type Route } from "../http";
import { customer, priceList, product } from "../factories";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const base = "^\\/api\\/v1\\/sales";
const customersPath = new RegExp(`${base}\\/customers$`);
const customerPath = new RegExp(`${base}\\/customers\\/([^/]+)$`);
const customerAction = new RegExp(`${base}\\/customers\\/([^/]+)\\/(block|unblock)$`);
const productsPath = new RegExp(`${base}\\/products$`);
const productPath = new RegExp(`${base}\\/products\\/([^/]+)$`);
const productAction = new RegExp(`${base}\\/products\\/([^/]+)\\/(archive|restore)$`);
const priceListsPath = new RegExp(`${base}\\/price-lists$`);
const priceListPath = new RegExp(`${base}\\/price-lists\\/([^/]+)(?:\\/(withdraw))?$`);

/** A customer's details as the API takes them; the credit limit given as nothing keeps the one held. */
function customerDetails(input: CustomerInput, held: Customer["creditLimit"] = null): Partial<Customer> {
  const limit = input.creditLimit;
  const creditLimit = limit?.amount ? { amount: Number(limit.amount), currency: limit.currency ?? "EUR" } : null;
  return {
    legalName: input.legalName ?? "", taxId: input.taxId ?? null, paymentTermsDays: input.paymentTermsDays ?? 30, basis: input.basis ?? "t",
    addresses: input.addresses ?? [], contacts: input.contacts ?? [], allowedSiteIds: input.allowedSiteIds ?? [], creditLimit: limit ? creditLimit : held,
  };
}

/** Sales (P3.1): customers, products, price list versions and the price on a date. */
export function salesRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const customers = versioned(s.customers, "sales.customer_not_found");
  const products = versioned(s.products, "sales.product_not_found");
  const priceLists = versioned(s.priceLists, "sales.price_list_not_found");

  const listCustomers = on("GET", customersPath, ({ url }) => {
    const status = query(url, "status");
    const search = (url.searchParams.get("search") ?? "").toLowerCase();
    const found = (c: Customer) => `${c.code} ${c.legalName} ${c.taxId ?? ""}`.toLowerCase().includes(search);
    return json(200, { items: s.customers.filter((c) => matches(status, c.status) && found(c)) });
  });

  const createCustomer = on("POST", customersPath, ({ body }) => {
    const input = body as CustomerInput;
    const id = testId(7000, s.customers.length + 1);
    return customers.add(customer({ ...customerDetails(input), id, code: (input.code ?? "").toUpperCase() }));
  });

  const customerRoute = on("*", customerPath, ({ method, body, ifMatch }, [id = ""]) => customers.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found.version)
      ? problem(409, "request.version_conflict")
      : save({ ...found, ...customerDetails(body as CustomerInput, found.creditLimit ?? null) });
  }));

  const blockCustomer = on("POST", customerAction, ({ body }, [id = "", action]) => customers.with(id, (found, save) => save(action === "block"
    ? { ...found, status: "blocked", blockedReason: (body as { reason: string }).reason }
    : { ...found, status: "active", blockedReason: null })));

  const listProducts = on("GET", productsPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.products.filter((p) => all || p.status === "active") });
  });

  const createProduct = on("POST", productsPath, ({ body }) => {
    const input = body as ProductInput;
    return products.add(product({
      id: testId(8000, s.products.length + 1), code: (input.code ?? "").toUpperCase(),
      name: input.name ?? "", materialId: input.materialId ?? "", saleUnit: input.saleUnit ?? "t",
    }));
  });

  const productRoute = on("*", productPath, ({ method, body, ifMatch }, [id = ""]) => products.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    const input = body as ProductInput;
    return stale(ifMatch, found.version)
      ? problem(409, "request.version_conflict")
      : save({ ...found, name: input.name ?? "", materialId: input.materialId ?? found.materialId, saleUnit: input.saleUnit ?? found.saleUnit });
  }));

  const archiveProduct = on("POST", productAction, (_, [id = "", action]) =>
    products.with(id, (found, save) => save({ ...found, status: action === "archive" ? "archived" : "active" })));

  const listPriceLists = on("GET", priceListsPath, ({ url }) => {
    const siteId = query(url, "siteId");
    return json(200, { items: s.priceLists.filter((l) => matches(siteId, l.siteId)) });
  });

  const createPriceList = on("POST", priceListsPath, ({ body }) => {
    const input = body as PriceListInput;
    return priceLists.add(priceList({
      id: testId(9000, s.priceLists.length + 1), siteId: input.siteId ?? "", customerId: input.customerId ?? null,
      currency: input.currency ?? "EUR", effectiveFrom: input.effectiveFrom ?? "2026-12-01", inForce: false,
      lines: (input.lines ?? []).map((l) => ({ productId: l.productId ?? "", unitPrice: Number(l.unitPrice) })),
    }));
  });

  const priceListRoute = on("*", priceListPath, (_, [id = "", action]) =>
    priceLists.with(id, (found, save) => (action === "withdraw" ? save({ ...found, status: "withdrawn" }) : json(200, found))));

  const price = on("GET", new RegExp(`${base}\\/prices$`), ({ url }) => {
    const quote = options.quotes?.[url.searchParams.get("productId") ?? ""];
    return quote ? json(200, quote) : problem(404, "sales.no_price");
  });

  return [
    listCustomers, createCustomer, blockCustomer, customerRoute, listProducts, createProduct, archiveProduct, productRoute,
    listPriceLists, createPriceList, priceListRoute, price,
  ];
}
