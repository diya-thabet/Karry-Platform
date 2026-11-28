import { nextVersion } from "./factories";

/** One call as a route sees it: the request, its URL, the identity path (without `/api/v1/identity`), the JSON body and `If-Match`. */
export interface Ctx {
  request: Request;
  url: URL;
  method: string;
  path: string;
  body: unknown;
  ifMatch: string | null;
}

/** An HTTP method a route answers; `*` answers any. */
export type Method = "GET" | "POST" | "PUT" | "DELETE" | "*";

/** Answers a call it knows, or null so the next route is asked. */
export type Route = (ctx: Ctx) => Response | null;

/** Answers a matched call, or null to let the next route answer; `params` are the pattern's groups ("" for a group that did not take part). */
export type Handler = (ctx: Ctx, params: string[]) => Response | null;

/** A record the API keeps in versions (H-C1). */
export interface Versioned {
  id: string;
  version: string;
}

export const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

export const problem = (status: number, code: string) =>
  json(status, { type: `https://karry.app/problems/${code}`, title: code, status, code, traceId: "trace-1" });

export const noContent = () => new Response(null, { status: 204 });

/** A file the API sends: its first bytes are enough for the tests. */
export const file = (bytes: number[], contentType: string, headers: Record<string, string> = {}) =>
  new Response(new Uint8Array(bytes), { status: 200, headers: { "Content-Type": contentType, ...headers } });

export { nextVersion };

/** The `n`th test ID of a series (`series` keeps the series of different records apart). */
export const testId = (series: number, n: number) => `0192f0c1-0000-7000-8000-${String(series + n).padStart(12, "0")}`;

/** A route for one method (`*`: any) and a path pattern matched on the whole path. */
export function on(method: Method, pattern: RegExp, handler: Handler): Route {
  return (ctx) => {
    if (method !== "*" && ctx.method !== method) {
      return null;
    }

    const match = pattern.exec(ctx.url.pathname);
    // A group that did not take part is undefined at run time, whatever the type says.
    return match ? handler(ctx, match.slice(1).map((group: string | undefined) => group ?? "")) : null;
  };
}

/** The first route's answer, in order. */
export function answer(routes: readonly Route[], ctx: Ctx): Response | null {
  for (const route of routes) {
    const response = route(ctx);
    if (response) {
      return response;
    }
  }

  return null;
}

/** As the API: a save on an older version than the one held is refused (H-C1); no `If-Match` is not checked. */
export const stale = (ifMatch: string | null, held: { version?: string | null }) => ifMatch !== null && ifMatch !== held.version;

/** The query parameter, or null when it is missing or empty. */
export function query(url: URL, name: string): string | null {
  const value = url.searchParams.get(name);
  return value === "" ? null : value;
}

/** True when there is no filter (`wanted` null or missing) or `value` equals it. */
export const matches = (wanted: string | null | undefined, value: string | null | undefined) => (wanted ?? value) === value;

/**
 * Records kept in versions: one found by ID, and its next version saved. Every save is a new version, as the API
 * does; `stamp` adds what else a save changes (a change time).
 */
export function versioned<T extends Versioned>(list: T[], notFound: string, stamp: (index: number) => Partial<T> = () => ({})) {
  return {
    /** Calls `then` with the record and its saver, or answers 404 `notFound`. */
    with(id: string, then: (found: T, save: (next: T) => Response) => Response): Response {
      const index = list.findIndex((record) => record.id === id);
      const found = list[index];
      if (!found) {
        return problem(404, notFound);
      }

      return then(found, (next) => {
        list[index] = { ...next, version: nextVersion(found.version), ...stamp(index) };
        return json(200, list[index]);
      });
    },
    /** Adds a new record and answers 201 with it. */
    add(record: T): Response {
      list.push(record);
      return json(201, record);
    },
  };
}
