import { json, on, type Route } from "../http";
import type { FakeApiOptions } from "../types";

/** The company's monthly reports (US-P3-INT-02): the archive and each PDF. */
export function reportRoutes(options: FakeApiOptions): Route[] {
  return [
    on("GET", /^\/api\/v1\/documents\/monthly-reports$/, () => json(200, options.monthlyReports ?? [])),
    on("GET", /^\/api\/v1\/documents\/monthly-reports\/([^/]+)$/, () =>
      new Response("%PDF-1.7", { status: 200, headers: { "Content-Type": "application/pdf" } })),
  ];
}
