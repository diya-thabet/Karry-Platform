import type { PriceRow } from "@karry/offline";

/**
 * The price a weighbridge desk previews at the second pass (P3.5 slice 5c, ADR-0045 §10), as the server's
 * `PriceRules.Resolve` and `TicketRules.Amounts` give it. Both sides read `tests/vectors/price-preview.json` in their
 * tests, so the preview is the price and amount the ticket freezes at issue.
 */

/** The sensitive field of a unit price: only a person whose roles read it on the site sees the preview. */
export const unitPriceField = "sales.prices.unit-price";

export interface DeskPrice {
  version: PriceRow;
  /** As the price list holds it: at most 4 decimals. */
  unitPrice: string;
  /** "customer" when the customer's own list gave the price, "site" otherwise. */
  source: "customer" | "site";
}

/** The version with the latest start (dates as "yyyy-MM-dd" compare as text). */
function latest(versions: PriceRow[]): PriceRow | null {
  return versions.reduce<PriceRow | null>((found, v) => (found === null || v.effectiveFrom > found.effectiveFrom ? v : found), null);
}

function priceIn(version: PriceRow | null, productId: string, source: DeskPrice["source"]): DeskPrice | null {
  const line = version?.lines.find((l) => l.productId === productId);
  return version && line ? { version, unitPrice: String(line.unitPrice), source } : null;
}

/**
 * The price of a product on a day (the company's day): the customer's latest version in force wins; when it has no
 * line for the product, or there is no customer, the site's latest version in force prices. Null: no price.
 */
export function priceOn(prices: PriceRow[], customerId: string | null, productId: string, date: string): DeskPrice | null {
  const inForce = prices.filter((v) => v.effectiveFrom <= date);
  const own = customerId === null ? null : priceIn(latest(inForce.filter((v) => v.customerId === customerId)), productId, "customer");
  return own ?? priceIn(latest(inForce.filter((v) => v.customerId === null)), productId, "site");
}

/** The digits after the point of an amount in this currency (TND 3, EUR 2, XOF 0), as ISO 4217 says. */
export function minorUnits(currency: string): number {
  return new Intl.NumberFormat("en", { style: "currency", currency }).resolvedOptions().maximumFractionDigits ?? 2;
}

const priceDecimals = 4;

/**
 * Unit price × net tonnes, rounded half away from zero to the currency's minor units, as text ("732.000"). In whole
 * integers (the price × 10⁴ times the kg is the amount × 10⁷), never in binary fractions.
 */
export function amountOf(unitPrice: string, netKg: number, currency: string): string {
  const digits = minorUnits(currency);
  const [whole = "0", fraction = ""] = unitPrice.split(".");
  const raw = BigInt(whole + fraction.padEnd(priceDecimals, "0")) * BigInt(netKg);
  const divisor = 10n ** BigInt(priceDecimals + 3 - digits);
  const text = ((raw + divisor / 2n) / divisor).toString().padStart(digits + 1, "0");
  return digits === 0 ? text : `${text.slice(0, -digits)}.${text.slice(-digits)}`;
}

/** The company's day of an instant, "yyyy-MM-dd", in the site's time zone. */
export function dayIn(timeZone: string, at: Date): string {
  const parts = new Intl.DateTimeFormat("en", { timeZone, year: "numeric", month: "2-digit", day: "2-digit" }).formatToParts(at);
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? "";
  return `${part("year")}-${part("month")}-${part("day")}`;
}
