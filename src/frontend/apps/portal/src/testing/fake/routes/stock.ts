import { json, on, problem, stale, testId, versioned, type Route } from "../http";
import type { FakeState } from "../state";
import type { Keeper, Store } from "../types";

const storesPath = /^\/api\/v1\/inventory\/warehouses$/;
const storePath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)$/;
const storeAction = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/(archive|restore)$/;
const candidatesPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/keeper-candidates$/;
const keepersPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/keepers$/;
const endPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/keepers\/([^/]+)\/end$/;

/** The company's stores and who keeps them. */
export function stockRoutes(s: FakeState): Route[] {
  return [...storeRoutes(s), ...keeperRoutes(s)];
}

function storeRoutes(s: FakeState): Route[] {
  const stores = versioned(s.stores, "inventory.warehouse_not_found");

  const list = on("GET", storesPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.stores.filter((store) => all || store.status === "active") });
  });

  const create = on("POST", storesPath, ({ body }) => {
    const input = body as { siteId: string; name: string; kind: string };
    const store: Store = { ...input, id: testId(500, s.stores.length + 1), status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
    s.stores.push(store);
    return json(201, store);
  });

  const one = on("*", storePath, ({ method, body, ifMatch }, [id = ""]) => stores.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, ...(body as { name: string; kind: string }) });
  }));

  const archive = on("POST", storeAction, (_, [id = "", action]) => stores.with(id, (found, save) =>
    save({ ...found, status: action === "archive" ? "archived" : "active" })));

  return [list, create, one, archive];
}

function keeperRoutes(s: FakeState): Route[] {
  const candidates = on("GET", candidatesPath, () => json(200, { items: s.keeperCandidates }));

  const listKeepers = on("GET", keepersPath, (_, [id = ""]) => json(200, { items: s.keepers[id] ?? [] }));

  const assign = on("POST", keepersPath, ({ body }, [id = ""]) => {
    const input = body as { userId: string; from: string; to: string | null };
    const person = s.keeperCandidates.find((candidate) => candidate.userId === input.userId);
    const keeper: Keeper = { ...input, id: testId(600, (s.keepers[id]?.length ?? 0) + 1), name: person?.name ?? "" };
    s.keepers[id] = [keeper, ...(s.keepers[id] ?? [])];
    return json(200, keeper);
  });

  const end = on("POST", endPath, ({ body }, [id = "", dutyId]) => {
    const keeper = s.keepers[id]?.find((duty) => duty.id === dutyId);
    if (!keeper) {
      return problem(404, "inventory.keeper_not_found");
    }

    keeper.to = (body as { lastDay: string }).lastDay;
    return json(200, keeper);
  });

  return [candidates, listKeepers, assign, end];
}
