import type { ConversionInput, DensityInput, MaterialInput } from "../types";
import { json, noContent, on, problem, stale, testId, versioned, type Route } from "../http";
import { convert, material, versionFrom } from "../factories";
import type { FakeState } from "../state";

const materialsPath = /^\/api\/v1\/materials$/;
const materialPath = /^\/api\/v1\/materials\/([^/]+)$/;
const materialAction = /^\/api\/v1\/materials\/([^/]+)\/(archive|restore)$/;
const densityPath = /^\/api\/v1\/materials\/([^/]+)\/densities\/([^/]+)$/;
const conversionPath = /^\/api\/v1\/materials\/([^/]+)\/conversions$/;

/** Materials with their density versions and conversions. */
export function materialsRoutes(s: FakeState): Route[] {
  // As the API: every saved change is a new version (densities included), and a save for an older one is refused (H-C1).
  const materials = versioned(s.materials, "materials.material_not_found", (index) => ({ changedAt: `2026-10-26T09:00:${String(index).padStart(2, "0")}Z` }));

  const list = on("GET", materialsPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.materials.filter((m) => all || m.status === "active") });
  });

  const create = on("POST", materialsPath, ({ body }) => {
    const input = body as MaterialInput;
    return materials.add(material({
      id: testId(0, s.materials.length + 1), code: (input.code ?? "").toUpperCase(), name: input.name ?? "",
      kind: input.kind ?? "raw-rock", densities: [versionFrom(input.effectiveFrom ?? "2026-10-26", input.densities)],
    }));
  });

  const one = on("*", materialPath, ({ method, body, ifMatch }, [id = ""]) => materials.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found.version) ? problem(409, "request.version_conflict") : save({ ...found, ...(body as { name: string; kind: string }) });
  }));

  const archive = on("*", materialAction, (_, [id = "", action]) => materials.with(id, (found, save) => save(action === "archive"
    ? { ...found, status: "archived", archivedAt: "2026-10-26T09:00:00Z" }
    : { ...found, status: "active", archivedAt: null })));

  const saveDensity = on("PUT", densityPath, ({ body }, [id = "", from = ""]) => materials.with(id, (found, save) => {
    const version = versionFrom(from, body as DensityInput);
    save({ ...found, densities: [...found.densities.filter((v) => v.effectiveFrom !== from), version].sort((a, b) => a.effectiveFrom.localeCompare(b.effectiveFrom)) });
    return json(200, version);
  }));

  const deleteDensity = on("DELETE", densityPath, (_, [id = "", from]) => materials.with(id, (found, save) => {
    save({ ...found, densities: found.densities.filter((v) => v.effectiveFrom !== from) });
    return noContent();
  }));

  const conversion = on("*", conversionPath, ({ body }, [id = ""]) =>
    materials.with(id, (found) => json(200, convert(found, body as ConversionInput))));

  return [list, create, one, archive, saveDensity, deleteDensity, conversion];
}
