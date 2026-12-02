// @vitest-environment node
import { readFileSync } from "node:fs";
import { checkTicket, deskWarnings, type TicketCheckInput, type WeightSource } from "./passTwoRules";

interface Vector {
  name: string;
  direction: "outbound" | "inbound";
  storedTareAllowed?: boolean;
  customerBlocked?: boolean;
  override?: { by: string; reason: string };
  first: { kg: number; source: WeightSource };
  second: { kg: number; source: WeightSource };
  expect: { net: number | null; error: string | null; flags: string[] };
  desk: { tareKg: number | null; maxPayloadKg: number | null; warnings: string[] };
}

// The file the server's TicketRuleVectorsTests reads too (ADR-0045 §8).
const { cases } = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/scale-ticket-rules.json", import.meta.url), "utf8")) as { cases: Vector[] };

const input = (v: Vector): TicketCheckInput => ({
  direction: v.direction, first: v.first, second: v.second, storedTareAllowed: v.storedTareAllowed ?? false,
  customerBlocked: v.customerBlocked ?? false, override: v.override ?? null,
});

describe("the second pass's rules, shared with the server (scale-ticket-rules.json)", () => {
  it("has cases", () => {
    expect(cases.length).toBeGreaterThan(10);
  });

  it.each(cases.map((c) => [c.name, c] as const))("%s", (_, vector) => {
    const check = checkTicket(input(vector));

    expect(check).toEqual(vector.expect);
    const truck = { tareKg: vector.desk.tareKg === null ? null : String(vector.desk.tareKg), maxPayloadKg: vector.desk.maxPayloadKg === null ? null : String(vector.desk.maxPayloadKg) };
    expect(deskWarnings(input(vector), check.net, truck)).toEqual(vector.desk.warnings);
  });
});
