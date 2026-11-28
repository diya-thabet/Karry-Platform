import type { Invoice, Subscription } from "../types";
import { json, nextVersion, on, problem, stale, type Route } from "../http";
import { subscriptionOf } from "../factories";
import type { FakeState } from "../state";

const plans = ["starter", "professional", "business", "enterprise"]
  .map((code) => ({ id: `plan-${code}`, code, version: 1, name: code, features: [], limits: {}, prices: [], publishedAt: "2026-09-01T00:00:00Z" }));

const statusAfter: Record<string, string> = { activate: "active", "missed-payment": "past_due", payment: "active", cancel: "cancelled" };

/** Plans, and each company's subscription and invoices for the operator console. */
export function billingRoutes(s: FakeState): Route[] {
  const { tenantSubscriptions, tenantInvoices } = s;
  const subscriptionOfTenant = (tenantId: string) => tenantSubscriptions[tenantId] ?? (tenantSubscriptions[tenantId] = subscriptionOf());
  const invoicesOf = (tenantId: string) => tenantInvoices[tenantId] ?? (tenantInvoices[tenantId] = []);
  const tenant = (rest: string) => new RegExp(`^\\/api\\/v1\\/billing\\/tenants\\/([^/]+)\\/${rest}$`);

  // As the API: every saved change (a state action included) is a new version; terms for an older one are refused (H-C1).
  const changeTerms = on("PUT", tenant("subscription"), ({ body, ifMatch }, [id = ""]) => {
    const current = subscriptionOfTenant(id);
    if (stale(ifMatch, current.version)) {
      return problem(409, "request.version_conflict");
    }

    return json(200, (tenantSubscriptions[id] = { ...current, ...(body as Partial<Subscription>), planVersion: 1, version: nextVersion(current.version) }));
  });

  const act = on("POST", tenant("subscription\\/actions"), ({ body }, [id = ""]) => {
    const current = subscriptionOfTenant(id);
    const status = statusAfter[(body as { action: string }).action] ?? current.status;
    const unpaidSince = status === "past_due" ? "2026-10-29T08:00:00Z" : null;
    return json(200, (tenantSubscriptions[id] = { ...current, status, statusSince: "2026-10-29T08:00:00Z", unpaidSince, version: nextVersion(current.version) }));
  });

  const addInvoice = on("POST", tenant("invoices"), ({ body }, [id = ""]) => {
    const invoices = invoicesOf(id);
    const input = body as Omit<Invoice, "id" | "paidOn">;
    if (invoices.some((invoice) => invoice.number === input.number)) {
      return problem(409, "billing.invoice_number_taken");
    }

    const invoice: Invoice = { ...input, id: `0192f0c1-0000-7000-8000-00000000f${String(invoices.length + 1).padStart(3, "0")}`, paidOn: null };
    invoices.unshift(invoice);
    return json(201, invoice);
  });

  const pay = on("POST", tenant("invoices\\/([^/]+)\\/payment"), ({ body }, [id = "", invoiceId]) => {
    const invoice = invoicesOf(id).find((candidate) => candidate.id === invoiceId);
    if (invoice) {
      invoice.paidOn = (body as { paidOn: string }).paidOn;
    }

    return json(200, invoice);
  });

  return [
    on("GET", /^\/api\/v1\/billing\/plans$/, () => json(200, { items: plans })),
    on("GET", tenant("subscription"), (_, [id = ""]) => json(200, subscriptionOfTenant(id))),
    changeTerms, act,
    on("GET", tenant("invoices"), (_, [id = ""]) => json(200, { items: invoicesOf(id) })),
    addInvoice, pay,
  ];
}
