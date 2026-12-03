import type { DeskTicketRecord, KarryOfflineDb } from "@karry/offline";

/** The time a truck may take at the desk, both passes together (sub-phases.md §P3.5: ≤ 90 s median). */
export const targetSeconds = 90;

/**
 * The weighmaster's clock at the desk (P3.5 slice 10, TC-P3-WB-020): it starts at the first thing done for a truck
 * (a key in the plate field, an open truck chosen) and stops when its pass is kept or signed, or is cancelled. Started
 * twice, it keeps its first start; stopped while not started, it measured nothing. `elapsed` reads it without stopping it.
 */
export interface WorkClock { begin: () => void; elapsed: () => number; stop: () => number }

export function workClock(now: () => number = Date.now): WorkClock {
  let started: number | null = null;
  const elapsed = () => (started === null ? 0 : Math.max(0, Math.round(now() - started)));
  return {
    begin: () => { started ??= now(); },
    elapsed,
    stop: () => {
      const ms = elapsed();
      started = null;
      return ms;
    },
  };
}

/**
 * Notes the truck's time at the desk on the ticket's print copy: its first pass's (if it was measured) and its
 * second's, and whether the desk was online at signing. The ticket record the weighmaster signed is not changed:
 * the time is the desk's measure, not a fact of the ticket.
 */
export async function noteTicketTime(db: KarryOfflineDb, ticket: DeskTicketRecord, time: { firstPassMs: number | undefined; secondPassMs: number; online: boolean }): Promise<DeskTicketRecord> {
  const deskTime = { ms: (time.firstPassMs ?? 0) + time.secondPassMs, online: time.online };
  await db.deskTickets.update(ticket.id, { deskTime });
  return { ...ticket, deskTime };
}

/** How long trucks took at the desk: how many were measured, the median in whole seconds and how many were within the target. */
export interface Timing { count: number; medianSeconds: number; withinTarget: number }

/** The median of the values (the mean of the two middle ones for an even count), or null for none. */
export function median(values: number[]): number | null {
  if (values.length === 0) {
    return null;
  }

  const sorted = [...values].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);
  return sorted.length % 2 === 1 ? sorted[middle] ?? null : ((sorted[middle - 1] ?? 0) + (sorted[middle] ?? 0)) / 2;
}

function timingOf(seconds: number[]): Timing | null {
  const middle = median(seconds);
  return middle === null ? null : { count: seconds.length, medianSeconds: Math.round(middle), withinTarget: seconds.filter((s) => s <= targetSeconds).length };
}

/** The desk's timing over the tickets given, all of them and online and offline apart; tickets with no time are left out. */
export function deskTiming(tickets: DeskTicketRecord[]): { all: Timing | null; online: Timing | null; offline: Timing | null } {
  const measured = tickets.flatMap((t) => (t.deskTime ? [{ seconds: t.deskTime.ms / 1000, online: t.deskTime.online }] : []));
  return {
    all: timingOf(measured.map((m) => m.seconds)),
    online: timingOf(measured.filter((m) => m.online).map((m) => m.seconds)),
    offline: timingOf(measured.filter((m) => !m.online).map((m) => m.seconds)),
  };
}
