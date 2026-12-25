import type { OutboxRecord, ReviewOutcomeRow } from "@karry/offline";
import { endCommand, startCommand } from "./meterState";

/** How far back "My history" goes (US-P2-FO-06 AC1); the server keeps the same 14 days of submissions. */
export const historyDays = 14;

/**
 * Where an entry stands as the tablet knows it (US-P2-FO-06 AC1): `queued` (signed, not yet stored by the server),
 * `submitted` (stored; with the flags a controller will look at), `rejected` (refused by the server, with its code),
 * then the controller's decision (P2.8, ADR-0037 §8): `approved`, or `refused` with the reason and comment.
 */
export type HistoryStatus = "queued" | "submitted" | "rejected" | "approved" | "refused";

export interface HistoryRow {
  entryId: string;
  /** Null when the start was signed on another tablet. */
  assetId: string | null;
  startedAt: string | null;
  startValue: string | null;
  endedAt: string | null;
  endValue: string | null;
  status: HistoryStatus;
  /** The code of the refusal, for a rejected entry. */
  code: string | null;
  flags: string[];
  /** The SHA-256 of the latest meter photo, for its thumbnail. */
  photo: string | null;
  /** The controller's reason and comment, for a refused entry. */
  review: { reasonCode: string | null; comment: string | null } | null;
  /** The start's values, to sign it again after a refusal. */
  start: { assetId: string; startValue: string; fuelStartPercent: number; remarks: string } | null;
}

interface Signed {
  record?: Record<string, unknown>;
  envelope?: { signer?: { userId?: unknown } };
}

const text = (value: unknown): string | null => (typeof value === "string" ? value : null);
const photoHash = (value: unknown) => (typeof value === "string" && value.startsWith("sha256:") ? value.slice(7) : null);

const isShiftCommand = (type: string) => type === startCommand || type === endCommand;

const isShiftSince = (command: OutboxRecord, since: number) => isShiftCommand(command.type) && !(Date.parse(command.deviceTime) < since);

/** The entry and record of one of this operator's shift commands of the period; null for any other command. */
function ownShiftRecord(command: OutboxRecord, operatorId: string, since: number): { entryId: string; record: Record<string, unknown> } | null {
  if (!isShiftSince(command, since)) {
    return null;
  }

  const { record, envelope } = command.payload as Signed;
  const entryId = text(record?.rootId);
  if (!record || entryId === null) {
    return null;
  }

  return envelope?.signer?.userId === operatorId ? { entryId, record } : null;
}

const blankRow = (entryId: string): HistoryRow => ({
  entryId, assetId: null, startedAt: null, startValue: null, endedAt: null, endValue: null, status: "submitted", code: null, flags: [], photo: null, review: null, start: null,
});

/** The start's values to sign it again after a refusal; none without a machine or a reading. */
function restartOf(row: HistoryRow, record: Record<string, unknown>): HistoryRow["start"] {
  if (row.assetId === null || row.startValue === null) {
    return null;
  }

  return { assetId: row.assetId, startValue: row.startValue, fuelStartPercent: Number(record.fuelStartPercent), remarks: text(record.remarks) ?? "" };
}

function readStart(row: HistoryRow, record: Record<string, unknown>) {
  row.assetId = text(record.assetId);
  row.startedAt = text(record.startedAt);
  row.startValue = text(record.startValue);
  row.photo = photoHash(record.startPhoto) ?? row.photo;
  row.start = restartOf(row, record);
}

function readEnd(row: HistoryRow, record: Record<string, unknown>) {
  row.endedAt = text(record.endedAt);
  row.endValue = text(record.endValue);
  row.photo = photoHash(record.endPhoto) ?? row.photo;
}

const stillToSend = (command: OutboxRecord) => command.status === "pending" || command.status === "waiting";

/** A refusal shows over everything, then what is still to send. */
function readStatus(row: HistoryRow, command: OutboxRecord) {
  if (command.status === "rejected") {
    row.status = "rejected";
    row.code = command.code;
  } else if (row.status !== "rejected" && stillToSend(command)) {
    row.status = "queued";
  }
}

/** The controller's decision, on an entry the server stored (the newest version decided counts). */
function readDecision(row: HistoryRow, outcomes: readonly ReviewOutcomeRow[]) {
  const decided = outcomes.filter((o) => o.recordId === row.entryId).sort((a, b) => b.recordVersion - a.recordVersion)[0];
  if (row.status !== "submitted" || !decided) {
    return;
  }

  const approved = decided.status === "approved";
  row.status = approved ? "approved" : "refused";
  row.review = approved ? null : { reasonCode: decided.reasonCode, comment: decided.comment };
}

const entryTime = (row: HistoryRow) => Date.parse(row.startedAt ?? row.endedAt ?? "") || 0;

/**
 * The operator's shift entries of the last {@link historyDays} days, newest first, from the commands this tablet
 * signed for them. One row per entry: its start and end, and the worst state of its commands (a refusal shows over
 * everything, then what is still to send).
 */
export function historyRows(commands: readonly OutboxRecord[], operatorId: string, now: Date, outcomes: readonly ReviewOutcomeRow[] = []): HistoryRow[] {
  const since = now.getTime() - historyDays * 24 * 60 * 60 * 1000;
  const rows = new Map<string, HistoryRow>();
  for (const command of [...commands].sort((a, b) => a.sequence - b.sequence)) {
    const own = ownShiftRecord(command, operatorId, since);
    if (!own) {
      continue;
    }

    const row = rows.get(own.entryId) ?? blankRow(own.entryId);
    (command.type === startCommand ? readStart : readEnd)(row, own.record);
    readStatus(row, command);
    row.flags = [...new Set([...row.flags, ...command.flags])];
    rows.set(own.entryId, row);
  }

  for (const row of rows.values()) {
    readDecision(row, outcomes);
  }

  return [...rows.values()].sort((a, b) => entryTime(b) - entryTime(a));
}
