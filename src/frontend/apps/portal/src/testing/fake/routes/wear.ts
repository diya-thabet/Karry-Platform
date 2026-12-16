import { json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";

const trajectoryPath = /^\/api\/v1\/maintenance\/components\/([^/]+)\/trajectory$/;

/** The wear chart of a fitted part (US-P4-ANA-01). */
export function wearRoutes(s: FakeState): Route[] {
  return [on("GET", trajectoryPath, (_, [id]) => {
    const found = s.trajectories.find((t) => t.installationId === id);
    return found ? json(200, found) : problem(404, "maintenance.installation_not_found");
  })];
}
