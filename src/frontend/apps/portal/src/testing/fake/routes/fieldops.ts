import type { Checklist, PublishChecklist, ShiftEntry } from "../types";
import { file, json, matches, on, problem, query, testId, type Route } from "../http";
import type { FakeState } from "../state";

type EntryTest = (entry: ShiftEntry) => boolean;

/** The period of shift dates of a search, both ends included (the history and its export). */
function inPeriod(url: URL): EntryTest {
  const [from, to] = [query(url, "from"), query(url, "to")];
  const date = (entry: ShiftEntry) => entry.shift?.date ?? "";
  return (entry) => (!from || date(entry) >= from) && (!to || date(entry) <= to);
}

/** The entries a search finds: by IDs, site, shift date, machine, operator and period; every test must hold. */
function search(entries: ShiftEntry[], url: URL): ShiftEntry[] {
  const ids = url.searchParams.getAll("ids");
  const tests: EntryTest[] = [
    (entry) => ids.length === 0 || ids.includes(entry.id),
    (entry) => matches(query(url, "siteId"), entry.siteId),
    (entry) => matches(query(url, "shiftDate"), entry.shift?.date),
    (entry) => matches(query(url, "assetId"), entry.assetId),
    (entry) => matches(query(url, "operatorId"), entry.operatorId),
    inPeriod(url),
  ];
  return entries.filter((entry) => tests.every((test) => test(entry)));
}

/** Checklist versions, newest first. */
const newestFirst = (checklists: Checklist[]) => [...checklists].sort((a, b) => Number(b.version) - Number(a.version));

/** The newest version of each machine type's checklist, by type. */
function newestPerType(checklists: Checklist[]): Checklist[] {
  const sorted = newestFirst(checklists);
  const latest = sorted.filter((c, index) => sorted.findIndex((n) => n.assetType === c.assetType) === index);
  return latest.sort((a, b) => a.assetType.localeCompare(b.assetType));
}

const searchEntries = (s: FakeState) => on("GET", /^\/api\/v1\/fieldops\/entries$/, ({ url }) => {
  s.entryCalls.push({ query: Object.fromEntries(url.searchParams) });
  return json(200, { items: search(s.entries, url), nextCursor: null });
});

const photo = (s: FakeState) => on("GET", /^\/api\/v1\/fieldops\/entries\/([^/]+)\/photos\/([^/]+)$/, (_, [id, hash = ""]) => {
  const reference = `sha256:${hash}`;
  const entry = s.entries.find((e) => e.id === id && (e.startPhoto === reference || e.endPhoto === reference));
  return entry ? file([0xff, 0xd8, 0xff, 0xd9], "image/jpeg") : problem(404, "fieldops.photo_not_found");
});

// The entry as it stands, its versions, and the entry before it on the same meter (ADR-0038 §2).
const entry = (s: FakeState) => on("GET", /^\/api\/v1\/fieldops\/entries\/([^/]+)$/, (_, [id]) => {
  const found = s.entries.find((e) => e.id === id);
  if (!found) {
    return problem(404, "fieldops.entry_not_found");
  }

  const before = s.entries.filter((e) => e.meterId === found.meterId && e.startedAt < found.startedAt);
  const previous = before.sort((a, b) => b.startedAt.localeCompare(a.startedAt))[0] ?? null;
  return json(200, { entry: found, versions: [found], previousOnMeter: previous });
});

const shiftReport = (s: FakeState) => on("GET", /^\/api\/v1\/documents\/shift-reports$/, ({ url }) => {
  s.shiftReportCalls.push(Object.fromEntries(url.searchParams));
  return file([0x25, 0x50, 0x44, 0x46], "application/pdf", { "X-Karry-Envelope": "0192f0c1-0000-7000-8000-00000000d001" });
});

// Safety holds: the list (open by default, released, all; by site) and the release of one (ADR-0035 §5).
const listHolds = (s: FakeState) => on("GET", /^\/api\/v1\/fieldops\/holds$/, ({ url }) => {
  const status = url.searchParams.get("status") ?? "open";
  const site = query(url, "siteId");
  const statusMatches = (released: boolean) => status === "all" || (status === "open") === !released;
  return json(200, { items: s.holds.filter((h) => statusMatches(h.release !== null) && matches(site, h.siteId)) });
});

const release = (s: FakeState) => on("*", /^\/api\/v1\/fieldops\/holds\/([^/]+)\/release$/, ({ body }, [id]) => {
  const index = s.holds.findIndex((h) => h.id === id);
  const found = s.holds[index];
  if (!found) {
    return problem(404, "fieldops.hold_not_found");
  }

  if (found.release) {
    return problem(409, "fieldops.hold_released");
  }

  const released = { holdId: found.id, assetId: found.assetId, releasedAt: "2026-11-19T10:00:00Z", releasedBy: "admin-1", reason: (body as { reason: string }).reason };
  s.holds[index] = { ...found, release: released };
  return json(200, released);
});

const versions = (s: FakeState) => on("GET", /^\/api\/v1\/fieldops\/checklists\/([^/]+)\/versions$/, (_, [type]) => {
  const found = newestFirst(s.checklists).filter((c) => c.assetType === type);
  return found.length === 0 ? problem(404, "fieldops.checklist_not_found") : json(200, { items: found });
});

// Publishing the next version of a machine type's checklist (ADR-0035 §2).
const publish = (s: FakeState) => on("*", /^\/api\/v1\/fieldops\/checklists\/([^/]+)\/versions$/, ({ body }, [type = ""]) => {
  const input = body as PublishChecklist;
  const current = newestFirst(s.checklists).find((c) => c.assetType === type);
  const items = (input.items ?? []).map((item) => ({ code: item.code ?? "", texts: item.texts ?? {}, critical: item.critical, photoOnNotOk: item.photoOnNotOk }));
  const published: Checklist = {
    id: testId(9000, s.checklists.length), assetType: type, version: Number(current?.version ?? 0) + 1, required: input.required, publishedAt: "2026-11-19T09:00:00Z", items,
  };
  s.checklists.push(published);
  return json(201, published);
});

/** Shift entries and their photos, shift reports, safety holds and checklist templates. */
export function fieldopsRoutes(s: FakeState): Route[] {
  return [
    ...[searchEntries, photo, entry, shiftReport, listHolds, release].map((route) => route(s)),
    on("*", /^\/api\/v1\/fieldops\/checklists$/, () => json(200, { items: newestPerType(s.checklists) })),
    versions(s), publish(s),
  ];
}
