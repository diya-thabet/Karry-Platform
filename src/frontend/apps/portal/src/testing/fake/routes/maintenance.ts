import type { components } from "@karry/api-client";
import { json, on, problem, stale, testId, versioned, type Route } from "../http";
import { fittedPart, libraryPart, part } from "../factories";
import type { FakeState } from "../state";

type PartInput = components["schemas"]["ComponentInput"];

const partsPath = /^\/api\/v1\/maintenance\/component-types$/;
const partPath = /^\/api\/v1\/maintenance\/component-types\/([^/]+)$/;
const partAction = /^\/api\/v1\/maintenance\/component-types\/([^/]+)\/(archive|restore)$/;
const libraryPath = /^\/api\/v1\/maintenance\/component-library$/;
const fromLibraryPath = /^\/api\/v1\/maintenance\/component-library\/([^/]+)$/;

const fittedPath = /^\/api\/v1\/maintenance\/assets\/([^/]+)\/components$/;
const removalPath = /^\/api\/v1\/maintenance\/components\/([^/]+)\/removal$/;

/** The parts on a machine (US-P4-MNT-02); the life of a removed one is what the test gave the fake. */
function fittedRoutes(s: FakeState): Route[] {
  const list = on("GET", fittedPath, (_, [assetId]) => json(200, { items: s.fitted.filter((f) => f.part.assetId === assetId), priceable: s.priceable }));

  const fit = on("POST", fittedPath, ({ body }, [assetId = ""]) => {
    const input = body as components["schemas"]["InstallInput"];
    const made = fittedPart({ assetId, position: input.position ?? "", partName: s.parts.find((p) => p.id === input.componentTypeId)?.sheet.name ?? "" });
    s.fitted.unshift({ ...made, id: testId(8, s.fitted.length + 1) });
    return json(201, s.fitted[0]);
  });

  const takeOff = on("POST", removalPath, ({ body }, [id]) => {
    const input = body as components["schemas"]["RemoveInput"];
    const found = s.fitted.find((f) => f.id === id);
    if (!found) {
      return problem(404, "maintenance.installation_not_found");
    }

    found.removal = {
      facts: { removedAt: "2026-12-14T08:00:00Z", reason: input.reason ?? "worn", readings: [] },
      achieved: [{ unit: "hours", amount: 300, estimated: false }],
    };
    return json(200, found);
  });

  return [list, fit, takeOff];
}

const alertsPath = /^\/api\/v1\/maintenance\/alerts$/;
const alertActionPath = /^\/api\/v1\/maintenance\/alerts\/([^/]+)\/actions$/;
const alertStockPath = /^\/api\/v1\/maintenance\/alerts\/([^/]+)\/stock$/;
const requestPath = /^\/api\/v1\/maintenance\/alerts\/purchase-request$/;
const settingsPath = /^\/api\/v1\/maintenance\/settings$/;

/** The state each action leads to. */
const after: Record<string, string> = { acknowledge: "acknowledged", order: "ordered", receive: "received", close: "closed", dismiss: "dismissed" };

/** The procurement alerts and the buffer (US-P4-MNT-12). */
function alertRoutes(s: FakeState): Route[] {
  const change = (id: string | undefined, to: Partial<components["schemas"]["AlertResponse"]>) => {
    const found = s.alerts.find((a) => a.id === id);
    return found ? json(200, Object.assign(found, to)) : problem(404, "maintenance.alert_not_found");
  };

  const list = on("GET", alertsPath, ({ url }) => {
    const all = url.searchParams.get("includeFinished") === "true";
    return json(200, { items: s.alerts.filter((a) => all || (a.status !== "closed" && a.status !== "dismissed")) });
  });

  const act = on("POST", alertActionPath, ({ body }, [id]) => {
    const input = body as components["schemas"]["AlertActionInput"];
    return change(id, { status: after[input.action ?? ""] ?? "open", orderReference: input.reference ?? null, dismissReason: input.reason ?? null });
  });

  const stock = on("PUT", alertStockPath, ({ body }, [id]) => change(id, { inStock: (body as components["schemas"]["AlertStockInput"]).inStock }));

  const settings = on("*", settingsPath, ({ method, body }) => {
    if (method === "PUT") {
      s.bufferDays = Number((body as components["schemas"]["MaintenanceSettingsInput"]).bufferDays);
    }

    return json(200, { bufferDays: s.bufferDays });
  });

  const request = on("GET", requestPath, () => json(200, {}));

  return [list, request, act, stock, settings];
}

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

  return [list, create, one, archive, library, take, ...fittedRoutes(s), ...alertRoutes(s)];
}
