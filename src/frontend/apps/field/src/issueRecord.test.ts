// @vitest-environment node
import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import type { StockItemRow } from "@karry/offline";
import { baseUnits, issueRecord, lineRefused, type IssueForm, type IssueLine } from "./issueRecord";
import { draftRefused, emptyLine, linesOf } from "./lineDraft";
import { nothingHeld, type Held } from "./storeStock";

interface Vectors { at: string; cases: { name: string; form: IssueForm; record: unknown }[] }
const vectors = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/issue-records.json", import.meta.url), "utf8")) as Vectors;

const item = (over: Partial<StockItemRow> = {}): StockItemRow => ({ id: "i1", code: "OIL-01", name: "Huile", unit: "l", tracking: "none", packs: [{ name: "Fût", quantity: "208.5" }], ...over });
const line = (over: Partial<IssueLine> = {}): IssueLine => ({ itemId: "i1", quantity: "1", pack: null, lot: null, serials: [], binId: null, ...over });

describe("the issue of parts a store tablet signs (US-P5-INV-05, ADR-0059)", () => {
  it.each(vectors.cases.map((c) => [c.name, c] as const))("builds %s member for member", (_name, c) => {
    expect(issueRecord(c.form, new Date(vectors.at))).toEqual({ record: c.record });
  });

  it("has no record without a line, without a reason for a machine, or with a piece twice", () => {
    const [order, machine] = vectors.cases.map((c) => c.form) as [IssueForm, IssueForm];
    const at = new Date(vectors.at);
    expect(issueRecord({ ...order, lines: [] }, at)).toEqual({ refused: "lines" });
    expect(issueRecord({ ...machine, reason: "  " }, at)).toEqual({ refused: "reason" });
    expect(issueRecord({ ...machine, lines: [...machine.lines, line({ itemId: machine.lines[0]?.itemId ?? "", serials: [" Sn-1"] })] }, at)).toEqual({ refused: "lines" });
  });

  it("counts packs exactly, and refuses what is finer than a thousandth of the unit", () => {
    expect(baseUnits(item(), line({ quantity: "2", pack: "Fût" }))).toBe(417_000n);
    expect(baseUnits(item(), line({ quantity: "0,001", pack: "Fût" }))).toBeUndefined();
    expect(baseUnits(item(), line({ pack: "Bidon" }))).toBeUndefined();
  });

  it.each([
    ["nothing", {}, line({ quantity: "0" }), "quantity"],
    ["less than nothing", {}, line({ quantity: "-1" }), "quantity"],
    ["no lot", { tracking: "lot" }, line({ lot: " " }), "lot"],
    ["no piece", { tracking: "serial" }, line(), "serials"],
    ["a piece twice", { tracking: "serial" }, line({ quantity: "2", serials: ["a", "A "] }), "serials"],
    ["no bin", {}, line(), "binId"],
  ] as const)("marks a line with %s", (_name, over, typed, field) => {
    expect(lineRefused(item(over), typed, true)).toBe(field);
  });

  it("makes a line for each bin the chosen pieces are in, and one for those typed", () => {
    const held: Held = { ...nothingHeld, serials: [{ serial: "A", binId: "b1" }, { serial: "B", binId: "b2" }, { serial: "C", binId: "b1" }] };
    const lines = linesOf(item({ tracking: "serial" }), { ...emptyLine, ticked: ["A", "B", "C"], typed: "x-9\n\n", binId: "b2" }, held);

    expect(lines.map((one) => [one.binId, one.quantity, one.serials])).toEqual([["b1", "2", ["A", "C"]], ["b2", "2", ["B", "X-9"]]]);
    expect(draftRefused(item({ tracking: "serial" }), lines, { others: [], storeHasBins: true })).toBeNull();
    expect(draftRefused(item({ tracking: "serial" }), lines, { others: [line({ serials: ["b"] })], storeHasBins: true })).toBe("serials");
  });
});
