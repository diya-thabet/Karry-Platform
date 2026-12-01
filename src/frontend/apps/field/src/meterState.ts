import type { KarryOfflineDb, MeterStateRow, OutboxRecord } from "@karry/offline";
import { instantTicks } from "./shiftRules";

export const startCommand = "fieldops.shift_entry.start.v1";
export const endCommand = "fieldops.shift_entry.end.v1";

/** A meter's last end and its running segment as this tablet knows them now: the pull, then its own commands. */
export type MeterState = Omit<MeterStateRow, "id">;

interface Segment {
  entryId: string;
  version: number;
  operatorId: string | null;
  startedAt: string | null;
  startValue: string | null;
  shiftDate: string | null;
  shiftCode: string | null;
  endedAt: string | null;
  endValue: string | null;
}

interface Signed {
  record?: Record<string, unknown>;
  envelope?: { signer?: { userId?: unknown } };
}

const text = (value: unknown): string | null => (typeof value === "string" ? value : null);
const ticks = (value: string | null) => (value === null ? null : instantTicks(value));

const blank = (entryId: string): Segment => ({
  entryId, version: 1, operatorId: null, startedAt: null, startValue: null, shiftDate: null, shiftCode: null, endedAt: null, endValue: null,
});

/** The pulled state as segments: the meter's last end (version 2) and its running segment. */
function pulledSegments(pulled: MeterStateRow | undefined): Map<string, Segment> {
  const segments = new Map<string, Segment>();
  if (pulled?.lastEnd) {
    segments.set(pulled.lastEnd.entryId, { ...blank(pulled.lastEnd.entryId), version: 2, endedAt: pulled.lastEnd.at, endValue: pulled.lastEnd.value });
  }

  if (pulled?.open) {
    segments.set(pulled.open.entryId, { ...blank(pulled.open.entryId), ...pulled.open });
  }

  return segments;
}

/** A start of this meter: its operator (the signer), time and reading. */
function applyStart(segments: Map<string, Segment>, entryId: string, payload: Signed) {
  const record = payload.record ?? {};
  segments.set(entryId, {
    ...(segments.get(entryId) ?? blank(entryId)),
    operatorId: text(payload.envelope?.signer?.userId), startedAt: text(record.startedAt), startValue: text(record.startValue),
  });
}

/** An end of a segment this tablet knows: its version, time and reading. */
function applyEnd(segments: Map<string, Segment>, entryId: string, record: Record<string, unknown>) {
  const segment = segments.get(entryId);
  if (segment) {
    segments.set(entryId, { ...segment, version: Number(record.version), endedAt: text(record.endedAt), endValue: text(record.endValue) });
  }
}

/** One of this tablet's commands applied: a start of this meter, or an end; anything else is ignored. */
function apply(segments: Map<string, Segment>, command: OutboxRecord, meterId: string) {
  const payload = command.payload as Signed;
  const entryId = text(payload.record?.rootId);
  if (!payload.record || entryId === null) {
    return;
  }

  if (command.type === endCommand) {
    applyEnd(segments, entryId, payload.record);
  } else if (command.type === startCommand && payload.record.meterId === meterId) {
    applyStart(segments, entryId, payload);
  }
}

/** An end with its time and reading. */
const hasEnd = (segment: Segment) => ticks(segment.endedAt) !== null && segment.endValue !== null;

/** A start with its time, reading and operator. */
const isStarted = (segment: Segment) => [segment.startedAt, segment.startValue, segment.operatorId].every((value) => value !== null);

/** The segment latest by `at` (one without a time never wins; the first of equal times does). */
function latest(segments: Segment[], at: (segment: Segment) => bigint | null): Segment | null {
  let best: Segment | null = null;
  let bestAt: bigint | null = null;
  for (const segment of segments) {
    const time = at(segment);
    if (time === null) {
      continue;
    }

    if (bestAt === null || time > bestAt) {
      best = segment;
      bestAt = time;
    }
  }

  return best;
}

/** A running segment that started before the last end was never ended (the server reads it so too). */
function startedBefore(open: Segment, lastEnd: Segment | null) {
  const ended = ticks(lastEnd?.endedAt ?? null);
  const started = ticks(open.startedAt);
  if (ended === null || started === null) {
    return false;
  }

  return started < ended;
}

const lastEndOf = (segment: Segment | null): MeterState["lastEnd"] =>
  (segment ? { entryId: segment.entryId, value: segment.endValue ?? "", at: segment.endedAt ?? "" } : null);

const openOf = (segment: Segment | null): MeterState["open"] => (segment
  ? {
    entryId: segment.entryId, version: segment.version, operatorId: segment.operatorId ?? "", startedAt: segment.startedAt ?? "",
    startValue: segment.startValue ?? "", shiftDate: segment.shiftDate, shiftCode: segment.shiftCode,
  }
  : null);

/**
 * Where a meter stands for the start and end screens (P2.5): the pulled state (FieldOps `meterStates`), corrected by
 * the shift commands this tablet signed and may not have sent yet, which are newer by construction. The last end is
 * the latest end known; the running segment is the latest started one without an end, unless it started before that
 * end (a segment never ended, as the server reads it: ADR-0034 §5). A refused command does not count.
 */
export function meterState(pulled: MeterStateRow | undefined, meterId: string, commands: readonly OutboxRecord[]): MeterState {
  const segments = pulledSegments(pulled);
  const ours = [...commands].filter((c) => c.status !== "rejected").sort((a, b) => a.sequence - b.sequence);
  for (const command of ours) {
    apply(segments, command, meterId);
  }

  const all = [...segments.values()];
  const lastEnd = latest(all.filter(hasEnd), (segment) => ticks(segment.endedAt));
  const open = latest(all.filter((segment) => !hasEnd(segment) && isStarted(segment)), (segment) => ticks(segment.startedAt));
  const running = open && !startedBefore(open, lastEnd) ? open : null;
  return { lastEnd: lastEndOf(lastEnd), open: openOf(running) };
}

/** {@link meterState} read from the tablet's database. */
export async function readMeterState(db: KarryOfflineDb, meterId: string): Promise<MeterState> {
  const commands = await db.outbox.where("status").anyOf("pending", "waiting", "confirmed").filter((c) => c.type === startCommand || c.type === endCommand).toArray();
  return meterState(await db.meterStates.get(meterId), meterId, commands);
}
