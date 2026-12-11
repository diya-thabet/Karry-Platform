import { json, on, type Route } from "../http";
import type { FakeApiOptions } from "../types";

/** The company's data exports (US-P3-OPS-04): a request is "preparing" at once. */
export function exportRoutes(options: FakeApiOptions): Route[] {
  const copies = [...(options.exports ?? [])];
  return [
    on("GET", /^\/api\/v1\/tenancy\/exports$/, () => json(200, copies)),
    on("POST", /^\/api\/v1\/tenancy\/exports$/, () => {
      const copy = { id: "0192f0c1-0000-7000-8000-00000000e002", status: "preparing", requestedAt: "2026-12-11T09:00:00Z", expiresAt: null, size: null };
      copies.unshift(copy);
      return json(202, copy);
    }),
    on("GET", /^\/api\/v1\/tenancy\/exports\/([^/]+)\/file$/, () =>
      new Response("PK", { status: 200, headers: { "Content-Type": "application/zip" } })),
  ];
}
