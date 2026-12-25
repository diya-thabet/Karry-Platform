/**
 * Local times on a site's clock (ADR-0024), resolved as NodaTime does on the server: inside a spring-forward gap a time
 * moves forward by the gap, inside a fall-back overlap it takes the earlier offset.
 */

import { isoDate } from "./isoTime";

const halfDayMs = 12 * 60 * 60 * 1000;
const formats = new Map<string, Intl.DateTimeFormat>();

function format(timeZone: string): Intl.DateTimeFormat {
  let found = formats.get(timeZone);
  if (!found) {
    found = new Intl.DateTimeFormat("en-US", {
      timeZone, hourCycle: "h23", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit",
    });
    formats.set(timeZone, found);
  }

  return found;
}

/** The wall-clock fields at an instant on the zone's clock, as if they were UTC (epoch milliseconds, whole seconds). */
function wallClock(timeZone: string, instant: number): number {
  const parts: Record<string, number> = {};
  for (const part of format(timeZone).formatToParts(new Date(instant))) {
    if (part.type !== "literal") {
      parts[part.type] = Number(part.value);
    }
  }

  return Date.UTC(parts.year ?? 0, (parts.month ?? 1) - 1, parts.day ?? 1, parts.hour ?? 0, parts.minute ?? 0, parts.second ?? 0);
}

/** The zone's offset from UTC at an instant, in milliseconds. */
function offsetAt(timeZone: string, instant: number): number {
  return wallClock(timeZone, instant) - Math.floor(instant / 1000) * 1000;
}

/**
 * The instant of a local date and time on the zone's clock (`local`: those fields as if they were UTC). A time that
 * happens twice (fall-back overlap) takes the earlier instant; one that does not happen (spring-forward gap) moves
 * forward by the gap, that is, it is read with the offset in force before the change.
 */
export function instantOf(timeZone: string, local: number): number {
  const before = offsetAt(timeZone, local - halfDayMs);
  const after = offsetAt(timeZone, local + halfDayMs);
  const valid = [...new Set([before, after])].map((offset) => local - offset).filter((instant) => offsetAt(timeZone, instant) === local - instant);
  return valid.length > 0 ? Math.min(...valid) : local - before;
}

/** The site's local date at an instant, "YYYY-MM-DD". */
export function localDate(timeZone: string, instant: number): string {
  return isoDate(wallClock(timeZone, instant));
}
