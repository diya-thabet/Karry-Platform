import { json, on, type Route } from "../http";
import type { FakeState } from "../state";

const previewPath = /^\/api\/v1\/maintenance\/preview$/;
const requestsPath = /^\/api\/v1\/billing\/upgrade-requests$/;
const leadsPath = /^\/api\/v1\/billing\/upgrade-leads$/;
const closePath = /^\/api\/v1\/billing\/tenants\/[^/]+\/upgrade-requests\/([^/]+)\/close$/;
const askedAt = "2027-01-10T08:00:00Z";

/** The upgrade preview, the company's requests and the operator's leads (US-P4-GRW-01). */
export function upgradeRoutes(s: FakeState): Route[] {
  return [
    on("GET", previewPath, () => json(200, { machines: 34, operatingHours: 1240, since: "2027-01-01" })),
    on("GET", requestsPath, () => json(200, { items: s.upgradeLeads.map((lead) => lead.request) })),
    on("POST", requestsPath, ({ body }) => {
      const request = { id: "request-1", feature: (body as { feature: string }).feature, requestedAt: askedAt, closedAt: null };
      s.upgradeLeads.push({ tenantId: "tenant-1", company: "Carrière A", request });
      return json(200, request);
    }),
    on("GET", leadsPath, () => json(200, { items: s.upgradeLeads })),
    on("POST", closePath, (_, [id]) => {
      const lead = s.upgradeLeads.find((candidate) => candidate.request.id === id);
      s.upgradeLeads = s.upgradeLeads.filter((candidate) => candidate !== lead);
      return json(200, { ...lead?.request, closedAt: askedAt });
    }),
  ];
}
