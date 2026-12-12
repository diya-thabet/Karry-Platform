import type { LastRefuelRow, OutboxRecord } from "@karry/offline";
import { lastReading, refuelsOf } from "./refuelHistory";

const machine = "asset-1";
const meter = "meter-1";
const nothing = { lastEnd: null, open: null };

const pulled: LastRefuelRow = { id: machine, at: "2026-12-09T06:00:00Z", litres: "80", meterId: meter, meterReading: "100.5" };

function command(sequence: number, record: Record<string, unknown>, status: OutboxRecord["status"] = "pending"): OutboxRecord {
  return { commandId: `c${String(sequence)}`, sequence, type: "fuel.dispense.record.v1", status, payload: { record } } as unknown as OutboxRecord;
}

const ours = (at: string, extra: Record<string, unknown> = {}) => ({ assetId: machine, at, litres: 120.25, meterId: meter, meterReading: 104, ...extra });

describe("what the tablet knows of a machine's earlier refuels (US-P3-FUEL-03 AC1)", () => {
  it("puts the pulled refuel and this tablet's own together, the latest first, whether or not they are sent yet", () => {
    const refuels = refuelsOf(machine, pulled, [command(1, ours("2026-12-09T07:00:00.000Z"))]);

    expect(refuels.map((r) => [r.litres, r.meterReading])).toEqual([["120.25", "104"], ["80", "100.5"]]);
  });

  it("keeps an own refuel made without a meter reading, with no value to compare with", () => {
    const refuels = refuelsOf(machine, undefined, [command(1, ours("2026-12-09T07:00:00.000Z", { meterId: undefined, meterReading: undefined }))]);

    expect(refuels).toEqual([{ at: "2026-12-09T07:00:00.000Z", litres: "120.25", meterId: null, meterReading: null }]);
    expect(lastReading(meter, nothing, refuels)).toBeNull();
  });

  it("leaves out a refused command and another machine's refuel", () => {
    const refuels = refuelsOf(machine, undefined, [command(1, ours("2026-12-09T07:00:00.000Z"), "rejected"), command(2, ours("2026-12-09T07:05:00.000Z", { assetId: "other" }))]);

    expect(refuels).toEqual([]);
  });

  it("takes the last reading from a shift when it is later than the refuel's, and from the refuel when that one is later", () => {
    const refuels = refuelsOf(machine, pulled, []);
    const ended = { lastEnd: { entryId: "e1", value: "103.0", at: "2026-12-09T08:00:00Z" }, open: null };
    const earlier = { lastEnd: { entryId: "e1", value: "98.0", at: "2026-12-08T16:00:00Z" }, open: null };

    expect(lastReading(meter, ended, refuels)).toEqual({ value: "103.0", at: "2026-12-09T08:00:00Z" });
    expect(lastReading(meter, earlier, refuels)).toEqual({ value: "100.5", at: "2026-12-09T06:00:00Z" });
  });

  it("takes the start of a running shift when nothing is later", () => {
    const open = { entryId: "e2", version: 1, operatorId: "u1", startedAt: "2026-12-09T09:00:00Z", startValue: "105.0", shiftDate: null, shiftCode: null };

    expect(lastReading(meter, { lastEnd: null, open }, refuelsOf(machine, pulled, []))).toEqual({ value: "105.0", at: "2026-12-09T09:00:00Z" });
  });

  it("ignores a refuel reading of another meter, and knows nothing without any reading", () => {
    const refuels = refuelsOf(machine, { ...pulled, meterId: "replaced-meter" }, []);

    expect(lastReading(meter, nothing, refuels)).toBeNull();
  });
});
