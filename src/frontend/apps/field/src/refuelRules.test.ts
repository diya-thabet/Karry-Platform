import { exceedsTank, readingsGap } from "./refuelRules";

describe("a refuel against the machine's tank", () => {
  it.each([
    ["105", 100, false], ["105,01", 100, true], ["400", 350, true], ["50", 100, false], ["abc", 100, false], ["", 100, false],
  ])("%s L into a %i L tank: over is %s (the server's 5 % tolerance)", (litres, tank, over) => {
    expect(exceedsTank(litres, tank)).toBe(over);
  });

  it("has no opinion without a tank size", () => {
    expect([exceedsTank("500", null), exceedsTank("500", undefined)]).toEqual([false, false]);
  });
});

describe("the totalizer readings against the litres typed", () => {
  const typed = (litres: string, before: string, after: string) => ({ litres, totalizerBefore: before, totalizerAfter: after, meterReading: "" });

  it("agree when the difference is the litres, whatever way the figures are typed", () => {
    expect(readingsGap(typed("120,25", "5 000", "5120.25"))).toBeNull();
  });

  it("differ by the readings' difference, exactly", () => {
    expect(readingsGap(typed("100", "5000", "5120,25"))).toBe("120.25");
  });

  it("say nothing while a figure is missing or not a number", () => {
    expect([readingsGap(typed("", "5000", "5100")), readingsGap(typed("100", "x", "5100")), readingsGap(typed("100", "5000", ""))]).toEqual([null, null, null]);
  });
});
