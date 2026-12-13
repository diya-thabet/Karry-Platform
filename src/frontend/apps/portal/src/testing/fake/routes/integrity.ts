import type { CaseFile } from "../../../integrity/casesApi";
import type { IntegrityFlag, IntegrityRule } from "../types";
import { json, matches, nextVersion, on, problem, query, stale, type Route } from "../http";
import type { FakeState } from "../state";

interface RuleInput { enabled: boolean; thresholds: Record<string, string> | null }

/** What a step of a gap settlement makes of the flag (ADR-0037 §7). */
function settled(flag: IntegrityFlag, step: string, body: unknown): IntegrityFlag {
  if (step === "settlement/approve") {
    return { ...flag, closedAt: "2026-11-25T09:00:00Z", closeReason: `settled:${flag.settlement?.reason ?? ""}` };
  }

  if (step === "settlement/decline") {
    return { ...flag, settlement: null };
  }

  const input = body as { reason?: string; comment?: string } | null;
  return { ...flag, settlement: { reason: input?.reason ?? "", comment: input?.comment ?? "", proposedBy: "test-user", proposedAt: "2026-11-25T08:00:00Z" } };
}

/** Flags open by default, closed or all; by site and rule (ADR-0036 §2). */
function flagged(flags: IntegrityFlag[], url: URL): IntegrityFlag[] {
  const status = url.searchParams.get("status") ?? "open";
  const [site, rule] = [query(url, "siteId"), query(url, "rule")];
  const statusMatches = (f: IntegrityFlag) => status === "all" || (status === "open") === (f.closedAt === null);
  return flags.filter((f) => statusMatches(f) && matches(site, f.siteId) && matches(rule, f.rule));
}

/** A page of `limit` flags after the `cursor` flag, with the next cursor while more are left. */
function page(matching: IntegrityFlag[], url: URL) {
  const limit = Number(url.searchParams.get("limit") ?? "50");
  const cursor = url.searchParams.get("cursor");
  const from = cursor ? matching.findIndex((f) => f.id === cursor) + 1 : 0;
  const items = matching.slice(from, from + limit);
  return { items, nextCursor: from + limit < matching.length ? (items.at(-1)?.id ?? null) : null };
}

/** A rule's new settings, as a new version. */
function changedRule(found: IntegrityRule, input: RuleInput): IntegrityRule {
  return {
    ...found, enabled: input.enabled, thresholds: found.thresholds.map((t) => ({ ...t, value: input.thresholds?.[t.name] ?? t.value })),
    changedAt: "2026-11-19T10:00:00Z", changedBy: "admin-1", version: nextVersion(found.version),
  };
}

// Settling a continuity gap (ADR-0037 §7): on the flag's version (If-Match), else 409.
const settle = (s: FakeState) => on("POST", /^\/api\/v1\/integrity\/flags\/([^/]+)\/(settle|settlement\/approve|settlement\/decline)$/, ({ body, ifMatch }, [id, step = ""]) => {
  const index = s.integrityFlags.findIndex((f) => f.id === id);
  const flag = s.integrityFlags[index];
  if (!flag) {
    return problem(404, "integrity.flag_not_found");
  }

  s.settlements.push({ action: step, ifMatch, body });
  if (ifMatch !== (flag.version ?? "")) {
    return problem(409, "request.version_conflict");
  }

  s.integrityFlags[index] = { ...settled(flag, step, body), version: nextVersion(flag.version ?? '"1"') };
  return json(200, s.integrityFlags[index]);
});

/** A rule's settings change on its version; a security rule cannot be switched off. */
const changeRule = (s: FakeState) => on("PUT", /^\/api\/v1\/integrity\/rules\/([^/]+)$/, ({ body, ifMatch }, [code]) => {
  const index = s.integrityRules.findIndex((r) => r.rule === code);
  const found = s.integrityRules[index];
  if (!found) {
    return problem(404, "integrity.rule_not_found");
  }

  const input = body as RuleInput;
  if (stale(ifMatch, found)) {
    return problem(409, "request.version_conflict");
  }

  return found.security && !input.enabled ? problem(400, "integrity.rule_locked") : json(200, (s.integrityRules[index] = changedRule(found, input)));
});

/** The cases opened during a test, by their flags; each change gives the case a new version. */
function caseRoutes(s: FakeState): Route[] {
  const files: CaseFile[] = [];
  const found = (id: string) => files.find((file) => file.case.id === id);
  const changed = (file: CaseFile | undefined, change: (file: CaseFile) => void) => {
    if (!file) {
      return problem(404, "integrity.case_not_found");
    }

    change(file);
    file.case = { ...file.case, version: nextVersion(file.case.version) };
    return json(200, file);
  };

  return [
    on("GET", /^\/api\/v1\/integrity\/cases$/, () => json(200, { items: files.map((file) => file.case) })),
    on("GET", /^\/api\/v1\/integrity\/cases\/([^/]+)$/, (_ctx, [id = ""]) => {
      const file = found(id);
      return file ? json(200, file) : problem(404, "integrity.case_not_found");
    }),
    on("GET", /^\/api\/v1\/integrity\/cases\/([^/]+)\/assignees$/, () => json(200, { items: [{ subject: "colleague-1", name: "Awa Camara" }] })),
    on("POST", /^\/api\/v1\/integrity\/cases$/, ({ body }) => {
      const input = body as { title: string; flagIds: string[] };
      const id = `0192f0c1-0000-7000-8000-0000000ca5${String(files.length).padStart(2, "0")}`;
      s.integrityFlags = s.integrityFlags.map((flag) => (input.flagIds.includes(flag.id) ? { ...flag, caseId: id } : flag));
      const file: CaseFile = {
        case: { id, siteId: null, title: input.title, assignee: null, openedAt: "2026-12-10T08:00:00Z", version: '"1"' },
        flags: s.integrityFlags.filter((flag) => input.flagIds.includes(flag.id)),
        comments: [],
      };
      files.push(file);
      return json(200, file);
    }),
    on("PUT", /^\/api\/v1\/integrity\/cases\/([^/]+)\/assignee$/, ({ body }, [id = ""]) =>
      changed(found(id), (file) => { file.case.assignee = (body as { assignee: string | null }).assignee; })),
    on("POST", /^\/api\/v1\/integrity\/cases\/([^/]+)\/comments$/, ({ body }, [id = ""]) => changed(found(id), (file) => {
      file.comments = [...file.comments, { id: `c-${String(file.comments.length)}`, at: "2026-12-10T09:00:00Z", by: "admin-1", text: (body as { text: string }).text }];
    })),
    on("POST", /^\/api\/v1\/integrity\/cases\/([^/]+)\/resolve$/, ({ body }, [id = ""]) => changed(found(id), (file) => {
      const conclusion = body as { resolution: string; comment: string };
      file.case = { ...file.case, resolvedAt: "2026-12-10T10:00:00Z", resolution: conclusion.resolution, resolutionComment: conclusion.comment };
    })),
  ];
}

/** Integrity flags (settling a gap included), cases and the company's rules. */
export function integrityRoutes(s: FakeState): Route[] {
  return [
    settle(s),
    ...caseRoutes(s),
    on("GET", /^\/api\/v1\/integrity\/dashboard$/, () => json(200, s.dashboard ?? { open: [], trend: [], counts: [] })),
    on("GET", /^\/api\/v1\/integrity\/leaderboard$/, () => json(200, { boards: s.boards ?? [] })),
    on("GET", /^\/api\/v1\/integrity\/flags$/, ({ url }) => json(200, page(flagged(s.integrityFlags, url), url))),
    on("GET", /^\/api\/v1\/integrity\/rules$/, () => json(200, { items: s.integrityRules })),
    changeRule(s),
    on("*", /^\/api\/v1\/integrity\/rules(?:\/[^/]+)?$/, () => problem(404, "integrity.rule_not_found")),
  ];
}
