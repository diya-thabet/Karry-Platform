import { on, type Route } from "../http";

/** A message to support (US-P3-OPS-02): accepted, nothing kept. */
export function feedbackRoutes(): Route[] {
  return [on("POST", /^\/api\/v1\/tenancy\/feedback$/, () => new Response(null, { status: 204 }))];
}
