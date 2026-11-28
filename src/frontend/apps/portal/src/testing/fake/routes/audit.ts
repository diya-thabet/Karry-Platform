import type { AuditEntry } from "../types";
import { json, matches, on, problem, query, type Route } from "../http";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

/** The entries a filter keeps: by person, site and event type, older than the cursor's sequence. */
function filtered(all: AuditEntry[], url: URL): AuditEntry[] {
  const [actor, site, eventType, cursor] = ["actor", "siteId", "eventType", "cursor"].map((name) => query(url, name));
  const before = (e: AuditEntry) => !cursor || Number(e.sequence) < Number(cursor);
  return all.filter((e) => matches(actor, e.actor) && matches(site, e.siteId) && matches(eventType, e.eventType) && before(e));
}

/** The audit viewer's API: filters by person, site and event, pages of `limit` by sequence, export, envelope verification, integrity check. */
export function auditRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const all = options.auditEntries ?? [];

  const entries = on("GET", /^\/api\/v1\/audit\/entries$/, ({ url }) => {
    const matching = filtered(all, url);
    const limit = Number(url.searchParams.get("limit") ?? 50);
    const page = matching.slice(0, limit);
    return json(200, { entries: page, nextCursor: matching.length > limit ? String(page.at(-1)?.sequence) : null });
  });

  const actors = on("GET", /^\/api\/v1\/audit\/actors$/, () => {
    const people = new Map(all.filter((e) => e.actor !== null).map((e) => [e.actor ?? "", e.actorName]));
    return json(200, { actors: [...people].sort(([a], [b]) => a.localeCompare(b)).map(([actor, name]) => ({ actor, name })) });
  });

  const exported = on("GET", /^\/api\/v1\/audit\/entries\/export\.csv$/, ({ url }) => {
    if (options.exportTooLarge === true) {
      return problem(400, "audit.export_too_large");
    }

    const rows = filtered(all, url).map((e) => `${String(e.sequence)};${e.occurredAt}`).join("\r\n");
    return new Response(`\uFEFFsequence;occurred_at\r\n${rows}`, { status: 200, headers: { "Content-Type": "text/csv; charset=utf-8" } });
  });

  const envelope = on("GET", /^\/api\/v1\/audit\/envelopes\/([^/]+)\/verification$/, (_, [id = ""]) => {
    const found = options.envelopeVerifications?.[id];
    return found ? json(200, found) : problem(404, "trust.envelope_not_found");
  });

  const verify = on("POST", /^\/api\/v1\/audit\/verify$/, () => {
    const found = options.verifyFinds ?? { valid: true, firstBrokenSequence: null, problem: null };
    const report = { ...found, entriesChecked: all.length, headHash: null, anchorsChecked: 1, verifiedAt: "2026-10-29T09:15:00Z" };
    s.verification = { verification: report, verifiedBy: "user-1", verifiedByName: "Amel Admin" };
    return json(200, report);
  });

  // Every call of the audit API is recorded with its query (filters, cursor), answered or not.
  const recorded = on("*", /^\/api\/v1\/audit(\/.*)?$/, ({ url }) => {
    s.auditCalls.push({ path: url.pathname, query: Object.fromEntries(url.searchParams) });
    return null;
  });

  return [
    recorded, entries, actors, exported, envelope,
    on("GET", /^\/api\/v1\/audit\/verifications\/latest$/, () => json(200, s.verification)),
    verify,
    on("*", /^\/api\/v1\/audit(\/.*)?$/, () => problem(404, "test.unknown_route")),
  ];
}
