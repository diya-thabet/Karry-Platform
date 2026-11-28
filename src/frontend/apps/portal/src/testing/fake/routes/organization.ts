import type { NonWorkingDay, ShiftPattern, SiteInput } from "../types";
import { json, noContent, on, problem, stale, testId, versioned, type Route } from "../http";
import { siteFrom } from "../factories";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const sitesPath = /^\/api\/v1\/organization\/sites$/;
const sitePath = /^\/api\/v1\/organization\/sites\/([^/]+)$/;
const siteAction = /^\/api\/v1\/organization\/sites\/([^/]+)\/(archive|restore)$/;
const patternsPath = /^\/api\/v1\/organization\/sites\/([^/]+)\/shift-patterns(?:\/([^/]+))?$/;
const daysPath = /^\/api\/v1\/organization\/sites\/([^/]+)\/non-working-days(?:\/([^/]+))?$/;
const instancesPath = /^\/api\/v1\/organization\/sites\/([^/]+)\/shift-instances$/;

/** Dated versions keyed by a date: one replaced (or added), kept in date order. */
function replaced<T>(list: T[] | undefined, dateOf: (item: T) => string, date: string, item: T): T[] {
  return [...(list ?? []).filter((x) => dateOf(x) !== date), item].sort((a, b) => dateOf(a).localeCompare(dateOf(b)));
}

/** Sites with their shift patterns, non-working days and shift instances. */
export function organizationRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const { patterns, days } = s;
  // As the API: every saved change is a new version, and a save for an older one is refused (H-C1).
  const sites = versioned(s.sites, "organization.site_not_found", (index) => ({ changedAt: `2026-10-26T09:00:${String(index).padStart(2, "0")}Z` }));

  const listSites = on("GET", sitesPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.sites.filter((site) => all || site.status === "active") });
  });

  const createSite = on("POST", sitesPath, ({ body }) => sites.add(siteFrom(testId(0, s.sites.length + 1), body as SiteInput)));

  const siteRoute = on("*", sitePath, ({ method, body, ifMatch }, [id = ""]) => sites.with(id, (site, save) => {
    if (method === "GET") {
      return json(200, site);
    }

    return stale(ifMatch, site.version)
      ? problem(409, "request.version_conflict")
      : save({ ...siteFrom(site.id, body as SiteInput), code: site.code, status: site.status, archivedAt: site.archivedAt });
  }));

  const archiveSite = on("*", siteAction, (_, [id = "", action]) => sites.with(id, (site, save) => save(action === "archive"
    ? { ...site, status: "archived", archivedAt: "2026-10-26T09:00:00Z" }
    : { ...site, status: "active", archivedAt: null })));

  const listPatterns = on("GET", patternsPath, (_, [id = ""]) => json(200, { items: patterns[id] ?? [] }));

  const savePattern = on("PUT", patternsPath, ({ body }, [id = "", from = ""]) => {
    const version: ShiftPattern = { id: `pattern-${from}`, effectiveFrom: from, changedAt: "2026-10-26T09:00:00Z", shifts: (body as { shifts: ShiftPattern["shifts"] }).shifts };
    patterns[id] = replaced(patterns[id], (p) => p.effectiveFrom, from, version);
    return json(200, version);
  });

  const deletePattern = on("DELETE", patternsPath, (_, [id = "", from]) => {
    patterns[id] = (patterns[id] ?? []).filter((p) => p.effectiveFrom !== from);
    return noContent();
  });

  const listDays = on("GET", daysPath, (_, [id = ""]) => json(200, { items: days[id] ?? [] }));

  const saveDay = on("PUT", daysPath, ({ body }, [id = "", date = ""]) => {
    const day: NonWorkingDay = { date, ...(body as { kind: string; name: string }) };
    days[id] = replaced(days[id], (d) => d.date, date, day);
    return json(200, day);
  });

  const deleteDay = on("DELETE", daysPath, (_, [id = "", date]) => {
    days[id] = (days[id] ?? []).filter((d) => d.date !== date);
    return noContent();
  });

  const instances = on("*", instancesPath, () => json(200, { items: options.instances ?? [] }));

  return [listSites, createSite, siteRoute, archiveSite, listPatterns, savePattern, deletePattern, listDays, saveDay, deleteDay, instances];
}
