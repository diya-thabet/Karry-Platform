import { json, on, type Route } from "../http";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const defaultUsage = [{ metric: "office-users", usage: 3, limit: 15, ceiling: 17, state: "within" }];

const subscription = {
  id: "01970000-0000-7000-8000-0000000000aa", status: "trial", statusSince: "2026-10-25T08:00:00Z", trialEndsAt: "2026-11-24T08:00:00Z",
  unpaidSince: null, planCode: "professional", planVersion: 1, period: "monthly", sites: 1, extraAssets: 0, addOns: {}, extraFeatures: [], limitOverrides: {},
};

/** Answered before a call is recorded or refused: what every page reads at sign-in. */
export function sessionRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  return [
    on("GET", /^\/api\/v1\/billing\/entitlements$/, () => json(200, {
      planCode: "professional", planVersion: 1, status: options.status ?? "trial", trialEndsAt: "2026-11-24T08:00:00Z",
      features: options.features ?? ["field-operations", "maintenance"], limits: { "office-users": 15 },
    })),
    on("GET", /^\/api\/v1\/tenancy\/current$/, () => json(200, s.tenant)),
    on("GET", /^\/api\/v1\/flags$/, () => json(200, { flags: options.flags ?? {} })),
    on("GET", /^\/api\/v1\/billing\/usage$/, ({ url }) => {
      s.sent.push({ method: "GET", path: url.pathname, body: null });
      return json(200, { items: options.usage ?? defaultUsage, snapshotOn: "2026-10-25" });
    }),
    on("GET", /^\/api\/v1\/billing\/subscription$/, () => json(200, subscription)),
  ];
}
