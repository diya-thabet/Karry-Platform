// @vitest-environment node
import { readFileSync } from "node:fs";
import type { CustomerRow, OpenTruckRecord, TruckRow } from "@karry/offline";
import type { Photo } from "./camera";
import { checkTicket, deskWarnings, passTwoResult, type PassTwoInput, type TicketCheckInput, type WeightSource } from "./passTwoRules";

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

describe("the second pass as typed at the desk", () => {
  const open = { direction: "outbound", firstPass: { kg: "14250" } } as OpenTruckRecord;
  const truck = { tareKg: "14250", maxPayloadKg: "26000" } as TruckRow;
  const blocked = { blocked: true } as CustomerRow;
  const photo = {} as Photo;
  const typed = (values: Partial<PassTwoInput>): PassTwoInput => ({ weight: "38 250", photo, overrideBy: "", overrideReason: "", ...values });

  it("has no result until the weight is one", () => {
    expect(passTwoResult(open, truck, null, typed({ weight: "" }))).toBeNull();
    expect(passTwoResult(open, truck, null, typed({ weight: "38,250" }))).toBeNull();
  });

  it("is ready to sign with a weight, its photo and no refusal", () => {
    expect(passTwoResult(open, truck, null, typed({}))).toEqual({ check: { net: 24000, error: null, flags: [] }, warnings: [], ready: true });
    expect(passTwoResult(open, truck, null, typed({ photo: null }))?.ready).toBe(false);
    expect(passTwoResult(open, truck, null, typed({ weight: "10000" }))?.ready).toBe(false);
  });

  it("takes a blocked customer's override only with who and why", () => {
    expect(passTwoResult(open, truck, blocked, typed({}))?.check.error).toBe("weighbridge.customer_blocked");
    expect(passTwoResult(open, truck, blocked, typed({ overrideBy: "Leila Mansour" }))?.ready).toBe(false);
    expect(passTwoResult(open, truck, blocked, typed({ overrideBy: "Leila Mansour", overrideReason: "Paiement reçu" }))).toMatchObject({ ready: true, check: { flags: ["RULE-WB-07"] } });
  });
});
