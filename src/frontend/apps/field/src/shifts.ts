import type { ShiftPatternRow } from "@karry/offline";
import { dateAt, isoDate, minutesOf } from "./isoTime";
import { instantOf, localDate } from "./zoneClock";

/**
 * Which shift an instant belongs to, on the tablet, with the server's rules (ADR-0024, ADR-0034 §2,
 * `ShiftCalendar.Resolve`): wall-clock shifts on the site's clock, the newest pattern version effective on the date,
 * nothing starting on a non-working day; the shift running at the instant, else the one starting within 60 minutes
 * after it. Local times resolve as NodaTime does on the server: inside a spring-forward gap a time moves forward by
 * the gap, inside a fall-back overlap it takes the earlier offset. Both sides read `tests/vectors/shift-resolution.json`.
 */

export interface ResolvedShift {
  /** The site's local date the shift starts on, "YYYY-MM-DD". */
  date: string;
  code: string;
  name: string;
  /** Epoch milliseconds. */
  startsAt: number;
  endsAt: number;
}

/** How long before a shift's start an entry still belongs to it (machines are warmed up). */
export const earlyStartMs = 60 * 60 * 1000;

const dayCodes = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"] as const;
const dayMs = 24 * 60 * 60 * 1000;
/** A site's shift calendar: its time zone, the versions of its shift pattern and its non-working days. */
export interface SiteCalendar {
  timeZone: string;
  versions: readonly ShiftPatternRow[];
  nonWorkingDays: ReadonlySet<string>;
}

const newestFirst = (a: ShiftPatternRow, b: ShiftPatternRow) => (a.effectiveFrom < b.effectiveFrom ? 1 : a.effectiveFrom > b.effectiveFrom ? -1 : 0);

const byCode = (a: ResolvedShift, b: ResolvedShift) => (a.code < b.code ? -1 : a.code > b.code ? 1 : 0);

/** The shifts of one pattern version starting on a local day; a shift ending at or before its start time ends the next day. */
function shiftsOn(timeZone: string, version: ShiftPatternRow, day: number): ResolvedShift[] {
  const date = isoDate(day);
  const weekday = dayCodes[new Date(day).getUTCDay()] ?? "sun";
  return version.shifts.filter((shift) => shift.days.includes(weekday)).map((shift) => {
    const startMinutes = minutesOf(shift.start);
    const endMinutes = minutesOf(shift.end);
    const startsAt = instantOf(timeZone, day + startMinutes * 60_000);
    const endsAt = instantOf(timeZone, day + (endMinutes > startMinutes ? 0 : dayMs) + endMinutes * 60_000);
    return { date, code: shift.code, name: shift.name, startsAt, endsAt };
  }).filter((shift) => shift.endsAt > shift.startsAt);
}

/** The shifts starting on each local date from `from` to `to` (inclusive), ordered by start then code. */
export function shiftsBetween(calendar: SiteCalendar, from: string, to: string): ResolvedShift[] {
  const ordered = [...calendar.versions].sort(newestFirst);
  const result: ResolvedShift[] = [];
  for (let day = dateAt(from); day <= dateAt(to); day += dayMs) {
    const date = isoDate(day);
    const version = ordered.find((v) => v.effectiveFrom <= date);
    if (version && !calendar.nonWorkingDays.has(date)) {
      result.push(...shiftsOn(calendar.timeZone, version, day));
    }
  }

  return result.sort((a, b) => a.startsAt - b.startsAt || byCode(a, b));
}

/** The shift an entry made at `instant` belongs to, or null (a gap between shifts, a non-working day). */
export function shiftAt(calendar: SiteCalendar, instant: number): ResolvedShift | null {
  const today = dateAt(localDate(calendar.timeZone, instant));
  const near = shiftsBetween(calendar, isoDate(today - dayMs), isoDate(today + dayMs));
  return near.find((s) => s.startsAt <= instant && instant < s.endsAt)
    ?? near.find((s) => s.startsAt - earlyStartMs <= instant && instant < s.startsAt)
    ?? null;
}
