import { json, on, type Route } from "../http";
import type { FakeApiOptions } from "../types";

/** The company's phone messages (US-P3-NOT-01 AC3). */
export function messageRoutes(options: FakeApiOptions): Route[] {
  return [on("GET", /^\/api\/v1\/notifications\/messages$/, () => json(200, options.phoneMessages ?? []))];
}
