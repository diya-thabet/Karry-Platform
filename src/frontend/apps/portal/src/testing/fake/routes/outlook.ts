import { json, on, type Route } from "../http";
import type { FakeState } from "../state";

const outlookPath = /^\/api\/v1\/maintenance\/replacement-outlook$/;

/** The replacements of the next 90 days (US-P4-ANA-02). */
export function outlookRoutes(s: FakeState): Route[] {
  return [on("GET", outlookPath, () => json(200, { today: "2027-01-10", replacements: s.replacements, undated: s.replacements.length === 0 ? 0 : 1 }))];
}
