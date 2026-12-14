import type { components } from "@karry/api-client";
import { json, on, problem, stale, testId, versioned, type Route } from "../http";
import { libraryPart, part } from "../factories";
import type { FakeState } from "../state";

type PartInput = components["schemas"]["ComponentInput"];

const partsPath = /^\/api\/v1\/maintenance\/component-types$/;
const partPath = /^\/api\/v1\/maintenance\/component-types\/([^/]+)$/;
const partAction = /^\/api\/v1\/maintenance\/component-types\/([^/]+)\/(archive|restore)$/;
const libraryPath = /^\/api\/v1\/maintenance\/component-library$/;
const fromLibraryPath = /^\/api\/v1\/maintenance\/component-library\/([^/]+)$/;

/** The catalogue of wear parts and the library (US-P4-MNT-01). */
export function maintenanceRoutes(s: FakeState): Route[] {
  const parts = versioned(s.parts, "maintenance.component_not_found");
  const nextId = () => testId(7, s.parts.length + 1);

  const list = on("GET", partsPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.parts.filter((p) => all || p.status === "active") });
  });

  const create = on("POST", partsPath, ({ body }) => parts.add(part(body as PartInput, { id: nextId() })));

  const one = on("*", partPath, ({ method, body, ifMatch }, [id = ""]) => parts.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, sheet: part(body as PartInput).sheet });
  }));

  const archive = on("*", partAction, (_, [id = "", action]) => parts.with(id, (found, save) =>
    save({ ...found, status: action === "archive" ? "archived" : "active" })));

  const library = on("GET", libraryPath, () => json(200, { items: s.library }));

  const take = on("POST", fromLibraryPath, ({ body }, [key]) => {
    const { name } = body as { name: string };
    const proposed = s.library.find((entry) => entry.key === key) ?? libraryPart();
    const taken = part({ name, category: proposed.category, assetTypes: proposed.assetTypes, lives: proposed.lives }, { id: nextId() });
    return parts.add({ ...taken, libraryKey: key ?? null, sheet: { ...taken.sheet, unconfirmed: true } });
  });

  return [list, create, one, archive, library, take];
}
