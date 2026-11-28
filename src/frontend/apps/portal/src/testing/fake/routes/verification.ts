import type { PolicyVersion, ReviewItem } from "../types";
import { json, matches, nextVersion, on, problem, query, type Route } from "../http";
import { reviewItem } from "../factories";
import type { FakeState } from "../state";

/** Shift entries' policy until one is published (ADR-0037 §5). */
const defaultPolicy: PolicyVersion = {
  version: 0, effectiveFrom: null, autoApprove: false, fourEyesHours: 2, fourEyesShare: 0.05, slaHours: 24, escalateTo: "site-manager", publishedAt: null, publishedBy: null,
};

const decided: Record<string, string> = { approve: "approved", reject: "rejected", correct: "corrected", "second-approve": "approved" };

/** Riskier first in a queue sorted by risk: escalated, then flagged. */
const risk = (item: ReviewItem) => (item.escalatedAt ? 2 : Number(item.flags.length > 0));

/** The filters of the queue: pending by default (or all); by site, flag and overdue. */
function wanted(url: URL): (item: ReviewItem) => boolean {
  const [site, flag] = [query(url, "siteId"), query(url, "flag")];
  const overdue = url.searchParams.get("overdue") === "true";
  const all = url.searchParams.get("status") === "all";
  const waiting = (item: ReviewItem) => all || item.status === "pending" || item.status === "awaiting_second";
  const flagged = (item: ReviewItem) => !flag || item.flags.includes(flag);
  return (item) => waiting(item) && matches(site, item.siteId) && flagged(item) && (!overdue || item.escalatedAt !== null);
}

/** The queue's items (ADR-0038 §1, §3), by risk on request (overdue, flagged, oldest); at most `limit`. */
function queue(items: ReviewItem[], url: URL): ReviewItem[] {
  const byRisk = url.searchParams.get("sort") === "risk";
  return items
    .filter(wanted(url))
    .map((item, index) => ({ item, index }))
    .sort((a, b) => (byRisk ? risk(b.item) - risk(a.item) : 0) || a.index - b.index)
    .map(({ item }) => item)
    .slice(0, Number(url.searchParams.get("limit") ?? "50"));
}

/** The page's ETag: its items and their versions. */
const tagOf = (items: ReviewItem[]) => `"${String(items.map((item) => `${item.id}.${item.version}`).join(";").length)}-${items.map((item) => item.id.slice(-4)).join("")}"`;

const publish = (s: FakeState) => on("PUT", /^\/api\/v1\/verification\/policies\/fieldops\.shift_entry$/, ({ body }) => {
  const input = body as Omit<PolicyVersion, "version" | "publishedAt" | "publishedBy">;
  if (Number(input.slaHours) < 1 || Number(input.slaHours) > 168) {
    return problem(400, "verification.policy_invalid");
  }

  const published: PolicyVersion = { ...input, version: s.policyVersions.length + 1, effectiveFrom: "2026-11-24T10:00:00Z", publishedAt: "2026-11-24T10:00:00Z", publishedBy: "admin-1" };
  s.policyVersions.push(published);
  return json(200, published);
});

// An ETag of the page and a 304 when the caller already has it.
const items = (s: FakeState) => on("GET", /^\/api\/v1\/verification\/items$/, ({ url, request }) => {
  const ifNoneMatch = request.headers.get("If-None-Match");
  s.queueCalls.push({ query: Object.fromEntries(url.searchParams), ifNoneMatch });
  const matching = queue(s.reviewItems, url);
  const tag = tagOf(matching);
  return ifNoneMatch === tag
    ? new Response(null, { status: 304, headers: { ETag: tag } })
    : new Response(JSON.stringify({ items: matching, nextCursor: null }), { status: 200, headers: { "Content-Type": "application/json", ETag: tag } });
});

// Bulk approval, all or nothing: every item at the version the reviewer saw (ADR-0037 §2).
const approveMany = (s: FakeState) => on("POST", /^\/api\/v1\/verification\/items\/approve$/, ({ body }) => {
  const asked = (body as { items?: { id: string; version: string }[] } | null)?.items ?? [];
  s.decisions.push({ action: "approve-many", ifMatch: null, body });
  if (asked.some((w) => s.reviewItems.find((i) => i.id === w.id)?.version !== w.version)) {
    return problem(409, "request.version_conflict");
  }

  const approved = asked.map((w) => {
    const index = s.reviewItems.findIndex((i) => i.id === w.id);
    const found = s.reviewItems[index] ?? reviewItem();
    return (s.reviewItems[index] = { ...found, status: "approved", version: nextVersion(found.version) });
  });
  return json(200, { batchId: "0192f0c1-0000-7000-8000-00000000eb01", items: approved });
});

/** A correction approves the item and queues the corrected version (waiting for a second approval beyond the thresholds). */
function corrected(s: FakeState, item: ReviewItem, done: ReviewItem): Response {
  const next = { ...item, id: `${item.id.slice(0, -4)}ffff`, recordVersion: Number(item.recordVersion) + 1, status: s.correctionWaits ? "awaiting_second" : "approved" };
  s.reviewItems.push(next);
  return json(200, { corrected: done, next });
}

// A decision on the version the reviewer saw (If-Match), else 409 (ADR-0037 §2).
const decide = (s: FakeState) => on("POST", /^\/api\/v1\/verification\/items\/([^/]+)\/(approve|reject|correct|second-approve)$/, ({ body, ifMatch }, [id, action = "approve"]) => {
  const index = s.reviewItems.findIndex((i) => i.id === id);
  const item = s.reviewItems[index];
  if (!item) {
    return problem(404, "verification.item_not_found");
  }

  s.decisions.push({ action, ifMatch, body });
  if (ifMatch !== item.version) {
    return problem(409, "request.version_conflict");
  }

  const done = (s.reviewItems[index] = { ...item, status: decided[action] ?? "approved", version: nextVersion(item.version) });
  return action === "correct" ? corrected(s, item, done) : json(200, done);
});

/** The review queue, its decisions and the review policy (ADR-0037, ADR-0038). */
export function verificationRoutes(s: FakeState): Route[] {
  return [
    on("GET", /^\/api\/v1\/verification\/policies$/, () =>
      json(200, { items: [{ recordType: "fieldops.shift_entry", current: s.policyVersions.at(-1) ?? defaultPolicy, versions: s.policyVersions }] })),
    ...[publish, items, approveMany, decide].map((route) => route(s)),
  ];
}
