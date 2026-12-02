// @vitest-environment node
import { readFileSync } from "node:fs";
import type { PriceRow } from "@karry/offline";
import { amountOf, dayIn, minorUnits, priceOn } from "./priceRules";

interface Vectors {
  resolution: {
    versions: { name: string; customer: string | null; effectiveFrom: string; lines: Record<string, string> }[];
    cases: { name: string; customer: string | null; product: string; date: string; expect: { version: string; unitPrice: string; source: string } | null }[];
  };
  amounts: { name: string; unitPrice: string; netKg: number; currency: string; amount: string }[];
}

const vectors = JSON.parse(readFileSync(new URL("../../../../../tests/vectors/price-preview.json", import.meta.url), "utf8")) as Vectors;

// Names stand for IDs, as in the server's tests; the version's name is its ID here.
const prices: PriceRow[] = vectors.resolution.versions.map((v) => ({
  id: v.name, customerId: v.customer, currency: "TND", effectiveFrom: v.effectiveFrom,
  lines: Object.entries(v.lines).map(([productId, unitPrice]) => ({ productId, unitPrice })),
}));

describe("the desk prices as the server (tests/vectors/price-preview.json)", () => {
  it.each(vectors.resolution.cases.map((c) => [c.name, c] as const))("%s", (_, c) => {
    const price = priceOn(prices, c.customer, c.product, c.date);

    expect(price && { version: price.version.id, unitPrice: price.unitPrice, source: price.source }).toEqual(c.expect);
  });

  it.each(vectors.amounts.map((c) => [c.name, c] as const))("%s", (_, c) => {
    expect(amountOf(c.unitPrice, c.netKg, c.currency)).toBe(c.amount);
  });
});

describe("the desk's price helpers", () => {
  it("knows each currency's minor units", () => {
    expect([minorUnits("TND"), minorUnits("EUR"), minorUnits("XOF")]).toEqual([3, 2, 0]);
  });

  it("takes a price that came as a JSON number", () => {
    const fromJson: PriceRow[] = [{ id: "v", customerId: null, currency: "TND", effectiveFrom: "2026-12-01", lines: [{ productId: "gravel", unitPrice: 30.5 }] }];
    expect(priceOn(fromJson, null, "gravel", "2026-12-01")?.unitPrice).toBe("30.5");
  });

  it("dates an instant on the site's day, not the device's", () => {
    const lateEvening = new Date("2026-12-01T23:30:00Z");
    expect(dayIn("Africa/Tunis", lateEvening)).toBe("2026-12-02");
    expect(dayIn("UTC", lateEvening)).toBe("2026-12-01");
  });
});
