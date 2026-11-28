import type { IntegrityFlag, IntegrityRule } from "../types";
import { json, matches, nextVersion, on, problem, query, stale, type Route } from "../http";
import type { FakeState } from "../state";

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

/** A rule's new settings; a security rule cannot be switched off. */
function changedRule(found: IntegrityRule, input: { enabled: boolean; thresholds: Record<string, string> | null }): IntegrityRule {
  return {
    ...found, enabled: input.enabled, thresholds: found.thresholds.map((t) => ({ ...t, value: input.thresholds?.[t.name] ?? t.value })),
    changedAt: "2026-11-19T10:00:00Z", changedBy: "admin-1", version: nextVersion(found.version),
  };
}

/** Integrity flags (settling a gap included) and the company's rules. */
export function integrityRoutes(s: FakeState): Route[] {
  const { integrityFlags, integrityRules, settlements } = s;

  // Settling a continuity gap (ADR-0037 §7): on the flag's version (If-Match), else 409.
  const settle = on("POST", /^\/api\/v1\/integrity\/flags\/([^/]+)\/(settle|settlement\/approve|settlement\/decline)$/, ({ body, ifMatch }, [id, step = ""]) => {
    const index = integrityFlags.findIndex((f) => f.id === id);
    const flag = integrityFlags[index];
    if (!flag) {
      return problem(404, "integrity.flag_not_found");
    }

    settlements.push({ action: step, ifMatch, body });
    if (ifMatch !== (flag.version ?? "")) {
      return problem(409, "request.version_conflict");
    }

    integrityFlags[index] = { ...settled(flag, step, body), version: nextVersion(flag.version ?? '"1"') };
    return json(200, integrityFlags[index]);
  });

  // A page of `limit` after the `cursor` flag.
  const flags = on("GET", /^\/api\/v1\/integrity\/flags$/, ({ url }) => {
    const matching = flagged(integrityFlags, url);
    const limit = Number(url.searchParams.get("limit") ?? "50");
    const cursor = url.searchParams.get("cursor");
    const from = cursor ? matching.findIndex((f) => f.id === cursor) + 1 : 0;
    const page = matching.slice(from, from + limit);
    return json(200, { items: page, nextCursor: from + limit < matching.length ? (page.at(-1)?.id ?? null) : null });
  });

  const changeRule = on("PUT", /^\/api\/v1\/integrity\/rules\/([^/]+)$/, ({ body, ifMatch }, [code]) => {
    const index = integrityRules.findIndex((r) => r.rule === code);
    const found = integrityRules[index];
    if (!found) {
      return problem(404, "integrity.rule_not_found");
    }

    const input = body as { enabled: boolean; thresholds: Record<string, string> | null };
    if (stale(ifMatch, found.version)) {
      return problem(409, "request.version_conflict");
    }

    return found.security && !input.enabled ? problem(400, "integrity.rule_locked") : json(200, (integrityRules[index] = changedRule(found, input)));
  });

  return [
    settle, flags,
    on("GET", /^\/api\/v1\/integrity\/rules$/, () => json(200, { items: integrityRules })),
    changeRule,
    on("*", /^\/api\/v1\/integrity\/rules(?:\/[^/]+)?$/, () => problem(404, "integrity.rule_not_found")),
  ];
}
