import type { Asset, AssetInput, Meter, Reading } from "../types";
import { file, json, on, problem, stale, testId, versioned, type Ctx, type Route } from "../http";
import { asset, meterOf } from "../factories";
import type { FakeState } from "../state";

const assetsPath = /^\/api\/v1\/assets$/;
const assetPath = /^\/api\/v1\/assets\/([^/]+)$/;
const assetPart = /^\/api\/v1\/assets\/([^/]+)\/(move|status|label|photo|fuel-tank)$/;
const metersPath = /^\/api\/v1\/assets\/([^/]+)\/meters$/;
const meterPart = /^\/api\/v1\/assets\/([^/]+)\/meters\/([^/]+)\/(readings|evidence|events|status)$/;

const machineTypes = [{ code: "excavator", defaultMeters: ["hours"], components: [] }, { code: "haul-truck", defaultMeters: ["hours", "km"], components: [] }];

/** The machines a search finds: by text (code, name, plate), status (not disposed by default), site and type. */
function search(assets: Asset[], url: URL): Asset[] {
  const q = (url.searchParams.get("q") ?? "").toLowerCase();
  const status = url.searchParams.get("status");
  const statusMatches = (a: Asset) => (status ? a.status === status : a.status !== "disposed");
  const textMatches = (a: Asset) => [a.code, a.name, a.plate ?? ""].some((text) => text.toLowerCase().includes(q));
  const placeMatches = (a: Asset) => (url.searchParams.get("siteId") ?? a.siteId) === a.siteId && (url.searchParams.get("type") ?? a.type) === a.type;
  return assets.filter((a) => statusMatches(a) && textMatches(a) && placeMatches(a));
}

/** A machine as the API registers it from the form or an import. */
function registered(input: AssetInput, id: string): Asset {
  return asset({
    id, code: (input.code ?? "").toUpperCase(), name: input.name ?? "", type: input.type ?? "", make: input.make ?? null, model: input.model ?? null,
    serialNumber: input.serialNumber ?? null, plate: input.plate ?? null, year: input.year ?? null, acquiredOn: input.acquiredOn ?? null,
    siteId: input.siteId ?? "", sites: [{ siteId: input.siteId ?? "", from: "2026-10-27T08:00:00Z" }],
  });
}

/** Machines with their meters, readings, events, labels and photos. */
export function assetsRoutes(s: FakeState): Route[] {
  const { meters, readings, meterEvents } = s;
  // As the API: every saved change is a new version (moves, status, photo, label included) (H-C1).
  const assets = versioned(s.assets, "assets.asset_not_found", (index) => ({ changedAt: `2026-10-27T09:00:${String(index).padStart(2, "0")}Z` }));

  /** What a change of one part of the machine makes of it. */
  const changedPart = (found: Asset, part: string, { method, body }: Ctx): Asset => {
    switch (part) {
      case "move": {
        const siteId = (body as { siteId: string }).siteId;
        return { ...found, siteId, sites: [...found.sites, { siteId, from: "2026-10-27T09:00:00Z" }] };
      }
      case "status":
        return { ...found, status: (body as { status: string }).status };
      case "label":
        return { ...found, label: "KRY1:NEWLABELTOKENAAAAAAAAAAA" };
      case "fuel-tank":
        return { ...found, fuelTankLitres: (body as { capacityLitres: number | null }).capacityLitres };
      default:
        return { ...found, photo: method === "PUT" ? { sha256: "a".repeat(64), contentType: "image/png", bytes: 4 } : null };
    }
  };

  /** A reading on the meter, refused when it goes backwards; the meter's last value follows. */
  const addReading = (assetId: string, meter: Meter, value: number): Response => {
    if (value < Number(meter.lastValue)) {
      return problem(400, "assets.reading_decreased");
    }

    const reading: Reading = { id: `reading-${String(Date.now())}`, value, readAt: "2026-10-27T10:00:00Z", recordedAt: "2026-10-27T10:00:00Z", recordedBy: "admin-1" };
    readings[meter.id] = [reading, ...(readings[meter.id] ?? [])];
    meters[assetId] = (meters[assetId] ?? []).map((m) => (m.id === meter.id ? { ...m, lastValue: value, lastReadAt: reading.readAt } : m));
    return json(201, reading);
  };

  const addEvent = (meter: Meter, body: unknown): Response => {
    const input = body as { kind: string; occurredAt: string; valueBefore: string | null; valueAfter: string | null; reason: string; photos: string[] };
    const saved = { id: `event-${String(Date.now())}`, ...input, recordedAt: "2026-11-19T10:00:00Z", recordedBy: "admin-1" };
    meterEvents[meter.id] = [...(meterEvents[meter.id] ?? []), saved];
    return json(201, saved);
  };

  const setMeterStatus = (assetId: string, meter: Meter, body: unknown): Response => {
    const next = { ...meter, status: (body as { status: string }).status };
    meters[assetId] = (meters[assetId] ?? []).map((m) => (m.id === meter.id ? next : m));
    return json(200, next);
  };

  /** The meter's own routes: readings, evidence photos, events and its status. */
  const meterRoute = (ctx: Ctx, assetId: string, meter: Meter, sub: string): Response => {
    const reading = sub === "readings" && ctx.method === "POST";
    const events = sub === "events" && ctx.method === "POST";
    switch (true) {
      case reading:
        return addReading(assetId, meter, Number((ctx.body as { value: string }).value));
      case sub === "readings":
        return json(200, { items: readings[meter.id] ?? [], nextCursor: null });
      case sub === "evidence":
        return json(200, { photo: `sha256:${"c".repeat(64)}` });
      case events:
        return addEvent(meter, ctx.body);
      case sub === "events":
        return json(200, { items: meterEvents[meter.id] ?? [] });
      default:
        return setMeterStatus(assetId, meter, ctx.body);
    }
  };

  return [
    on("GET", /^\/api\/v1\/assets\/types$/, () => json(200, { items: machineTypes })),
    on("*", /^\/api\/v1\/assets\/labels\/sheet$/, () => file([0x25, 0x50, 0x44, 0x46], "application/pdf")),
    on("GET", assetsPath, ({ url }) => json(200, { items: search(s.assets, url), nextCursor: null })),
    on("POST", assetsPath, ({ body }) => assets.add(registered(body as AssetInput, testId(0, s.assets.length + 1)))),
    on("*", assetPath, ({ method, body, ifMatch }, [id = ""]) => assets.with(id, (found, save) => {
      if (method === "GET") {
        return json(200, found);
      }

      return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, ...(body as object) });
    })),
    on("GET", /^\/api\/v1\/assets\/([^/]+)\/photo$/, () => file([0x89, 0x50, 0x4e, 0x47], "image/png")),
    on("*", assetPart, (ctx, [id = "", part = ""]) => assets.with(id, (found, save) => save(changedPart(found, part, ctx)))),
    on("GET", metersPath, (_, [id = ""]) => assets.with(id, () => json(200, { items: meters[id] ?? [] }))),
    on("POST", metersPath, ({ body }, [id = ""]) => assets.with(id, () => {
      const list = meters[id] ?? [];
      const input = body as { kind: string; initialReading: string };
      const added = meterOf({ id: `meter-${String(list.length + 1)}`, kind: input.kind, lastValue: Number(input.initialReading), initialReading: Number(input.initialReading) });
      meters[id] = [...list, added];
      return json(201, added);
    })),
    on("*", meterPart, (ctx, [id = "", meterId, sub = ""]) => {
      const meter = (meters[id] ?? []).find((m) => m.id === meterId);
      return meter ? meterRoute(ctx, id, meter, sub) : problem(404, "test.unknown_route");
    }),
  ];
}
