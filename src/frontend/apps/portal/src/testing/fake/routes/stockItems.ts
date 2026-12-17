import { file, json, on, problem, stale, testId, versioned, type Route } from "../http";
import type { FakeState } from "../state";
import type { Item, ItemInput } from "../types";

const labelsPath = /^\/api\/v1\/inventory\/items\/labels\/sheet$/;
const itemsPath = /^\/api\/v1\/inventory\/items$/;
const itemPath = /^\/api\/v1\/inventory\/items\/([^/]+)$/;
const itemAction = /^\/api\/v1\/inventory\/items\/([^/]+)\/(archive|restore)$/;

/** The sheet as the API would keep it: a capital code. */
const sheetOf = (body: unknown) => {
  const input = body as ItemInput;
  return { ...input, code: (input.code ?? "").toUpperCase() } as Item["sheet"];
};

/** The company's list of items. */
export function stockItemRoutes(s: FakeState): Route[] {
  const items = versioned(s.items, "inventory.item_not_found");

  const list = on("GET", itemsPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.items.filter((item) => all || !item.archived) });
  });

  const create = on("POST", itemsPath, ({ body }) => {
    const sheet = sheetOf(body);
    if (s.items.some((item) => item.sheet.code === sheet.code)) {
      return problem(409, "inventory.item_code_taken");
    }

    const item: Item = { id: testId(700, s.items.length + 1), sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
    s.items.push(item);
    return json(201, item);
  });

  const one = on("*", itemPath, ({ method, body, ifMatch }, [id = ""]) => items.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, sheet: sheetOf(body) });
  }));

  const archive = on("POST", itemAction, (_, [id = "", action]) => items.with(id, (found, save) =>
    save({ ...found, archived: action === "archive" })));

  const labels = on("POST", labelsPath, () => file([37, 80, 68, 70], "application/pdf"));

  return [labels, list, create, one, archive];
}
