/**
 * A meter value for a test's shifts: tenths of an hour since 1970, so each test (and each run on the same database)
 * starts at or above where the earlier ones ended on the shared machine PEL-01 (a start below the last end is refused).
 */
export function meterNow(): string {
  const tenths = Math.floor(Date.now() / 360_000);
  return `${String(Math.floor(tenths / 10))}.${String(tenths % 10)}`;
}

/**
 * A row's "start → end" as the portal writes it in French ("492 135,5 → 492 135,5 h"): thousands apart by any space
 * (Intl uses a narrow no-break space), a decimal comma. Finds a test's entries among those of the other specs.
 */
export function shownAs(value: string): RegExp {
  return shownRange(value, value);
}

/** A row's "start → end" when they differ (a corrected entry), written as {@link shownAs} writes one value. */
export function shownRange(start: string, end: string): RegExp {
  const number = (value: string) => {
    const [whole = "", tenths = "0"] = value.split(".");
    return `${whole.replace(/\B(?=(\d{3})+(?!\d))/gu, " ").split(" ").join("\\s?")}(,${tenths})?`;
  };
  return new RegExp(`${number(start)}\\s*→\\s*${number(end)}\\s*h`, "u");
}
