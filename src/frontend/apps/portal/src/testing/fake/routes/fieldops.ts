import type { Checklist, PublishChecklist, ShiftEntry } from "../types";
import { file, json, matches, on, problem, query, testId, type Route } from "../http";
import type { FakeState } from "../state";

/** The entries a search finds: by IDs, site, shift date, machine, operator and a period of shift dates (both ends included). */
function search(entries: ShiftEntry[], url: URL): ShiftEntry[] {
  const ids = url.searchParams.getAll("ids");
  const [site, day, asset, operator] = ["siteId", "shiftDate", "assetId", "operatorId"].map((name) => query(url, name));
  const [from, to] = [query(url, "from"), query(url, "to")];
  const dated = (entry: ShiftEntry) => (!from || (entry.shift?.date ?? "") >= from) && (!to || (entry.shift?.date ?? "") <= to);
  const placed = (entry: ShiftEntry) => matches(site, entry.siteId) && matches(day, entry.shift?.date) && matches(asset, entry.assetId);
  return entries.filter((entry) => (ids.length === 0 || ids.includes(entry.id)) && placed(entry) && matches(operator, entry.operatorId) && dated(entry));
}

/** The newest version of each machine type's checklist, by type. */
function newestPerType(newestFirst: Checklist[]): Checklist[] {
  const latest = newestFirst.filter((c, index) => newestFirst.findIndex((n) => n.assetType === c.assetType) === index);
  return latest.sort((a, b) => a.assetType.localeCompare(b.assetType));
}

/** Shift entries and their photos, shift reports, safety holds and checklist templates. */
export function fieldopsRoutes(s: FakeState): Route[] {
  const { entries, holds, checklists, entryCalls, shiftReportCalls } = s;
  const newestFirst = () => [...checklists].sort((a, b) => Number(b.version) - Number(a.version));

  const searchEntries = on("GET", /^\/api\/v1\/fieldops\/entries$/, ({ url }) => {
    entryCalls.push({ query: Object.fromEntries(url.searchParams) });
    return json(200, { items: search(entries, url), nextCursor: null });
  });

  const photo = on("GET", /^\/api\/v1\/fieldops\/entries\/([^/]+)\/photos\/([^/]+)$/, (_, [id, hash = ""]) => {
    const entry = entries.find((e) => e.id === id);
    const reference = `sha256:${hash}`;
    return entry && (entry.startPhoto === reference || entry.endPhoto === reference)
      ? file([0xff, 0xd8, 0xff, 0xd9], "image/jpeg")
      : problem(404, "fieldops.photo_not_found");
  });

  // The entry as it stands, its versions, and the entry before it on the same meter (ADR-0038 §2).
  const entry = on("GET", /^\/api\/v1\/fieldops\/entries\/([^/]+)$/, (_, [id]) => {
    const found = entries.find((e) => e.id === id);
    if (!found) {
      return problem(404, "fieldops.entry_not_found");
    }

    const previous = entries.filter((e) => e.meterId === found.meterId && e.startedAt < found.startedAt).sort((a, b) => b.startedAt.localeCompare(a.startedAt))[0] ?? null;
    return json(200, { entry: found, versions: [found], previousOnMeter: previous });
  });

  const shiftReport = on("GET", /^\/api\/v1\/documents\/shift-reports$/, ({ url }) => {
    shiftReportCalls.push(Object.fromEntries(url.searchParams));
    return file([0x25, 0x50, 0x44, 0x46], "application/pdf", { "X-Karry-Envelope": "0192f0c1-0000-7000-8000-00000000d001" });
  });

  // Safety holds: the list (open by default, released, all; by site) and the release of one (ADR-0035 §5).
  const listHolds = on("GET", /^\/api\/v1\/fieldops\/holds$/, ({ url }) => {
    const status = url.searchParams.get("status") ?? "open";
    const site = query(url, "siteId");
    return json(200, { items: holds.filter((h) => (status === "all" || (status === "open") === (h.release === null)) && matches(site, h.siteId)) });
  });

  const release = on("*", /^\/api\/v1\/fieldops\/holds\/([^/]+)\/release$/, ({ body }, [id]) => {
    const index = holds.findIndex((h) => h.id === id);
    const found = holds[index];
    if (!found) {
      return problem(404, "fieldops.hold_not_found");
    }

    if (found.release) {
      return problem(409, "fieldops.hold_released");
    }

    const released = { holdId: found.id, assetId: found.assetId, releasedAt: "2026-11-19T10:00:00Z", releasedBy: "admin-1", reason: (body as { reason: string }).reason };
    holds[index] = { ...found, release: released };
    return json(200, released);
  });

  // Checklist templates: the newest per machine type, every version of one type, publish the next (ADR-0035 §2).
  const listChecklists = on("*", /^\/api\/v1\/fieldops\/checklists$/, () => json(200, { items: newestPerType(newestFirst()) }));

  const versions = on("GET", /^\/api\/v1\/fieldops\/checklists\/([^/]+)\/versions$/, (_, [type]) => {
    const found = newestFirst().filter((c) => c.assetType === type);
    return found.length === 0 ? problem(404, "fieldops.checklist_not_found") : json(200, { items: found });
  });

  const publish = on("*", /^\/api\/v1\/fieldops\/checklists\/([^/]+)\/versions$/, ({ body }, [type = ""]) => {
    const input = body as PublishChecklist;
    const current = newestFirst().find((c) => c.assetType === type);
    const published: Checklist = {
      id: testId(9000, checklists.length), assetType: type, version: Number(current?.version ?? 0) + 1, required: input.required, publishedAt: "2026-11-19T09:00:00Z",
      items: (input.items ?? []).map((item) => ({ code: item.code ?? "", texts: item.texts ?? {}, critical: item.critical, photoOnNotOk: item.photoOnNotOk })),
    };
    checklists.push(published);
    return json(201, published);
  });

  return [searchEntries, photo, entry, shiftReport, listHolds, release, listChecklists, versions, publish];
}
