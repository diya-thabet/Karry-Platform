import { trimEnd } from "../text";

/**
 * A typed decimal as the API takes it ("12,5" → "12.5"), kept as text so no precision is lost; null when it is not
 * a plain non-negative decimal.
 */
export function decimalText(text: string): string | null {
  const value = text.trim().replace(",", ".");
  return /^\d+(\.\d+)?$/.test(value) ? value : null;
}

/** A decimal text times 10^places, exactly (percent ↔ fraction): ("4.5", -2) → "0.045". */
export function shiftDecimal(text: string, places: number): string {
  const [whole = "0", fraction = ""] = text.split(".");
  let digits = whole + fraction;
  let point = whole.length + places;
  if (point < 0) {
    digits = "0".repeat(-point) + digits;
    point = 0;
  }

  digits = digits.padEnd(point, "0");
  const integer = digits.slice(0, point).replace(/^0+(?=\d)/, "") || "0";
  const rest = trimEnd(digits.slice(point), "0");
  return rest ? `${integer}.${rest}` : integer;
}

/** The loose density for a bank density and a swell factor (ρ_loose = ρ_bank / (1 + s)), to 4 decimals as the API keeps them. */
export function looseFromSwell(bank: string, swellPercent: string): string | null {
  const b = Number(bank);
  const s = Number(swellPercent) / 100;
  return Number.isFinite(b) && Number.isFinite(s) && b > 0 && s > -1 ? String(Math.round((b / (1 + s)) * 10_000) / 10_000) : null;
}

/** The swell factor in percent for bank and loose densities (s = ρ_bank / ρ_loose − 1), to 1 decimal. */
export function swellPercent(bank: string, loose: string): string | null {
  const b = Number(bank);
  const l = Number(loose);
  return Number.isFinite(b) && Number.isFinite(l) && b > 0 && l > 0 ? String(Math.round((b / l - 1) * 1000) / 10) : null;
}
