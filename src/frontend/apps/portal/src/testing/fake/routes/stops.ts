import { json, on, type Route } from "../http";
import type { FakeState } from "../state";

const proposalsPath = /^\/api\/v1\/maintenance\/grouping-proposals$/;
const mechanicsPath = /^\/api\/v1\/maintenance\/grouping-proposals\/mechanics$/;
const acceptPath = /^\/api\/v1\/maintenance\/grouping-proposals\/accept$/;

/** Grouped stops (US-P4-MNT-14). */
export function stopRoutes(s: FakeState): Route[] {
  const list = on("GET", proposalsPath, () => json(200, { formulaVersion: "grp-1", tolerance: 5, stops: s.stops, notPlaced: s.notPlaced }));
  const mechanics = on("GET", mechanicsPath, () => json(200, { people: [{ subject: "mech-1", name: "Sami Ben Ali" }] }));
  const accept = on("POST", acceptPath, () => {
    s.stops.length = 0;
    return json(200, { workOrders: [] });
  });
  return [list, mechanics, accept];
}
