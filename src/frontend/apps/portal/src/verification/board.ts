import type { components } from "@karry/api-client";
import type { ReviewItem, ShiftEntry } from "./queue";

type Shift = components["schemas"]["ShiftInstanceResponse"];
type Machine = components["schemas"]["AssetResponse"];

/** Where a machine stands in a shift (US-P2-VER-08 AC1). */
export type MachineState = "not_started" | "running" | "missing_end" | "ended";

/** How the decisions on a machine's entries of the shift stand. */
export type ReviewState = "none" | "pending" | "decided";

export interface BoardMachine {
  machine: Machine;
  state: MachineState;
  review: ReviewState;
  flags: number;
  entries: ShiftEntry[];
}

export interface BoardShift {
  shift: Shift;
  machines: BoardMachine[];
  /** Planned: the site's machines in service; the others count what they say. */
  counts: { planned: number; started: number; ended: number; missingEnd: number; pendingReviews: number; flagged: number };
}

/** What the board is made from: one site and date. */
export interface BoardSource {
  shifts: Shift[];
  machines: Machine[];
  entries: ShiftEntry[];
  items: ReviewItem[];
}

/** A segment still open this long after its shift ended has a missing end (RULE-FO-08's default grace, ADR-0038 §5). */
export const missingEndAfterMs = 60 * 60_000;

/**
 * The board of one site and date (US-P2-VER-08): for each shift, each machine of the site in service, from the entries
 * resolved to that shift (their shift code) and the review items of those entries. Several segments of one machine in
 * a shift (a handover) count together: open if one is open, ended when all are.
 */
export function boardOf(site: BoardSource, now: Date): BoardShift[] {
  const inService = site.machines.filter((machine) => machine.status === "active");
  return site.shifts.map((shift) => {
    const late = now.getTime() >= new Date(shift.endsAt).getTime() + missingEndAfterMs;
    const entries = site.entries.filter((entry) => entry.shift?.code === shift.code && entry.shift.date === shift.date);
    const rows = inService.map((machine): BoardMachine => {
      const mine = entries.filter((entry) => entry.assetId === machine.id);
      const reviews = site.items.filter((item) => mine.some((entry) => entry.id === item.recordId));
      return { machine, state: machineState(mine, late), review: reviewState(reviews), flags: mine.reduce((sum, entry) => sum + entry.flags.length, 0), entries: mine };
    });
    return { shift, machines: rows, counts: countsOf(rows) };
  });
}

/** Where a machine stands from its entries of the shift; `late`: an end was due by now. */
function machineState(entries: ShiftEntry[], late: boolean): MachineState {
  if (entries.length === 0) {
    return "not_started";
  }

  if (entries.every((entry) => entry.status !== "open")) {
    return "ended";
  }

  return late ? "missing_end" : "running";
}

function reviewState(items: ReviewItem[]): ReviewState {
  if (items.length === 0) {
    return "none";
  }

  return items.some((item) => item.status === "pending" || item.status === "awaiting_second") ? "pending" : "decided";
}

function countsOf(rows: BoardMachine[]): BoardShift["counts"] {
  const count = (counted: (row: BoardMachine) => boolean) => rows.filter(counted).length;
  return {
    planned: rows.length,
    started: count((row) => row.state !== "not_started"),
    ended: count((row) => row.state === "ended"),
    missingEnd: count((row) => row.state === "missing_end"),
    pendingReviews: count((row) => row.review === "pending"),
    flagged: count((row) => row.flags > 0),
  };
}
