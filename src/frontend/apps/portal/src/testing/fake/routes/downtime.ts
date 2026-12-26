import type { components } from "@karry/api-client";
import { downtimeEvent } from "../factories";
import { json, on, problem, testId, type Route } from "../http";
import type { FakeState } from "../state";

const downtimePath = /^\/api\/v1\/maintenance\/assets\/([^/]+)\/downtime$/;
const recordDowntimePath = /^\/api\/v1\/maintenance\/downtime$/;
const causePath = /^\/api\/v1\/maintenance\/downtime\/([^/]+)\/cause$/;
const endPath = /^\/api\/v1\/maintenance\/downtime\/([^/]+)\/end$/;
const backlogPath = /^\/api\/v1\/maintenance\/work-orders\/backlog$/;
const kpiPath = /^\/api\/v1\/maintenance\/kpis$/;

/** Downtime (US-P4-MNT-11) and the figures of a type (US-P4-ANA-02). */
export function downtimeRoutes(s: FakeState): Route[] {
  const list = on("GET", downtimePath, (_, [id]) => json(200, { siteId: null, items: s.downtime.filter((d) => d.assetId === id) }));
  const record = on("POST", recordDowntimePath, ({ body }) => {
    const input = body as components["schemas"]["DowntimeInput"];
    const made = downtimeEvent({ id: testId(10, s.downtime.length + 1), assetId: input.assetId ?? "", startedAt: input.startedAt ?? "", endedAt: input.endedAt ?? null, cause: input.cause ?? "", note: input.note ?? "" });
    s.downtime.unshift(made);
    return json(201, made);
  });
  const correct = on("PUT", causePath, ({ body }, [id]) => {
    const found = s.downtime.find((d) => d.id === id);
    if (!found) {
      return problem(404, "maintenance.downtime_not_found");
    }

    found.cause = (body as { cause: string }).cause;
    return json(200, found);
  });
  const end = on("PUT", endPath, ({ body }, [id]) => {
    const found = s.downtime.find((d) => d.id === id && d.source === "manual" && d.endedAt == null);
    if (!found) {
      return problem(409, "maintenance.downtime_end_refused");
    }

    found.endedAt = (body as { endedAt: string }).endedAt;
    return json(200, found);
  });
  const kpis = on("GET", kpiPath, () => (s.kpis ? json(200, s.kpis) : problem(400, "maintenance.kpi_query_invalid")));
  const backlog = on("GET", backlogPath, () => json(200, s.backlog));
  return [list, record, correct, end, kpis, backlog];
}
