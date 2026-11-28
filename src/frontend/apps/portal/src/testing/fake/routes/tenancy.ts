import type { Tenant } from "../types";
import { json, on, problem, stale, type Route } from "../http";
import { operatorTenant } from "../factories";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const tenantsPath = /^\/api\/v1\/tenancy\/tenants$/;

/** The companies' monthly recurring revenue, one total per currency. */
function mrrTotals(tenants: FakeState["operatorTenants"]) {
  const mrr = new Map<string, number>();
  for (const t of tenants.filter((t) => t.mrr !== null && t.mrrCurrency)) {
    mrr.set(t.mrrCurrency ?? "", (mrr.get(t.mrrCurrency ?? "") ?? 0) + Number(t.mrr));
  }

  return [...mrr].map(([currency, amount]) => ({ currency, amount }));
}

/** The operator console's companies and the company settings (logo included). */
export function tenancyRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const { operatorTenants } = s;

  // The operator's token has no second factor yet (ADR-0029 §5).
  const mfa = on("*", tenantsPath, () => (options.operatorWithoutMfa?.() === true ? problem(401, "auth.mfa_required") : null));

  const listTenants = on("GET", tenantsPath, () =>
    json(200, { tenants: [...operatorTenants].sort((a, b) => a.name.localeCompare(b.name)), mrr: mrrTotals(operatorTenants) }));

  const createTenant = on("POST", tenantsPath, ({ body }) => {
    const input = body as { slug: string; name: string; admin: { email: string } | null };
    const created = operatorTenant({ id: `0192f0c1-0000-7000-8000-0000000c${String(operatorTenants.length + 1).padStart(4, "0")}`, slug: input.slug, name: input.name, mrr: 0 });
    operatorTenants.push(created);
    const adminInvitation = input.admin ? { invited: true, delivered: options.invitationDelivered ?? true, error: null } : null;
    return json(201, { id: created.id, slug: created.slug, name: created.name, createdAt: "2026-10-29T08:00:00Z", adminInvitation });
  });

  const settings = on("PUT", /^\/api\/v1\/tenancy\/settings$/, ({ body, ifMatch }) =>
    stale(ifMatch, s.tenant.version) ? problem(409, "request.version_conflict") : json(200, s.changed(body as Partial<Tenant>)));

  const logo = on("*", /^\/api\/v1\/tenancy\/settings\/logo$/, ({ method }) => {
    // The next change number names the new logo, as the API's cache-busting version does.
    const logoUrl = method === "PUT" ? `/api/v1/tenancy/public/${s.tenant.slug}/logo?v=${String(s.changes)}` : null;
    return json(200, s.changed({ logoUrl }));
  });

  return [mfa, listTenants, createTenant, settings, logo];
}
