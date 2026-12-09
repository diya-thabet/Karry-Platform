// @vitest-environment node
import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { decimalUnits, deliveryRecord, dipRecord, dispenseRecord, otherUseRecord, type Built } from "./fuelRecords";

interface Typed { at: string; [member: string]: unknown }
interface Vectors {
  cases: { name: string; kind: string; typed: Typed; record: unknown }[];
  refused: { name: string; kind: string; typed: Typed; field: string }[];
}

const vectors = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/fuel-records.json", import.meta.url), "utf8")) as Vectors;

/** Builds the record of a vector's kind from what was typed (the instant arrives as text in the file). */
function build(kind: string, typed: Typed): Built<unknown> {
  const form = { ...typed, at: new Date(typed.at) } as never;
  const builders: Record<string, (f: never) => Built<unknown>> = { dip: dipRecord, delivery: deliveryRecord, dispense: dispenseRecord, otherUse: otherUseRecord };
  return (builders[kind] as (f: never) => Built<unknown>)(form);
}

describe("the fuel records a tablet signs (tests/vectors/fuel-records.json)", () => {
  it.each(vectors.cases.map((c) => [c.name, c] as const))("builds %s member for member", (_name, c) => {
    expect(build(c.kind, c.typed)).toEqual({ record: c.record });
  });

  it.each(vectors.refused.map((c) => [c.name, c] as const))("refuses %s and marks %s's field", (_name, c) => {
    expect(build(c.kind, c.typed)).toEqual({ refused: c.field });
  });
});

describe("typed numbers", () => {
  it.each([
    ["42,5", 1, 425n], ["42.5", 1, 425n], ["5 000", 2, 500000n], ["5 000,5", 2, 500050n], ["-3,5", 1, -35n], ["0", 2, 0n], ["7", 1, 70n],
  ])("reads %s at %i decimals as %s units, exactly", (typed, scale, units) => {
    expect(decimalUnits(typed, scale)).toBe(units);
  });

  it.each(["", "abc", "1,2,3", "1e3", "12.345", "0x10", "1 2 3a", ",5", "1234567890"])("refuses %j", (typed) => {
    expect(decimalUnits(typed, 2)).toBeUndefined();
  });
});
