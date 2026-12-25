import { useEffect, useState } from "react";
import { ArrowLeft, FilePen } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { KarryOfflineDb } from "@karry/offline";
import { Button, StatusChip } from "@karry/ui";
import { readDraft, saveDraft } from "./drafts";
import { historyDays, historyRows, type HistoryRow } from "./historyRows";
import { refusalReasons } from "./refusals";
import { meterTenths, meterText } from "./shiftRules";
import type { Session } from "./unlock";

const chip = { queued: "pending", submitted: "ok", rejected: "error", approved: "ok", refused: "error" } as const;
const flagKeys: Record<string, string> = {
  "RULE-FO-01": "field.history.flag.continuity",
  "RULE-FO-02": "field.history.flag.delta",
  END_BEFORE_START: "field.history.flag.endBeforeStart",
  SHIFT_OUTSIDE_PATTERN: "field.history.flag.outsideShift",
  ASSET_NOT_ON_SITE: "field.history.flag.notOnSite",
  OVERLAP: "field.history.flag.overlap",
  ASSET_UNSAFE: "field.history.flag.unsafe",
};

interface Shown extends HistoryRow {
  machine: string;
  thumbnail: string | null;
}

function base64(bytes: Uint8Array): string {
  let text = "";
  for (const byte of bytes) {
    text += String.fromCharCode(byte);
  }

  return btoa(text);
}

async function machineCode(db: KarryOfflineDb, row: HistoryRow): Promise<string> {
  const machine = row.assetId ? await db.assets.get(row.assetId) : undefined;
  return machine?.code ?? "—";
}

async function thumbnailUrl(db: KarryOfflineDb, row: HistoryRow): Promise<string | null> {
  const photo = row.photo ? await db.blobs.get(row.photo) : undefined;
  return photo?.thumbnail ? `data:image/webp;base64,${base64(photo.thumbnail)}` : null;
}

/** The operator's entries with each machine's code and the meter photo's thumbnail, as this tablet holds them. */
async function shownRows(db: KarryOfflineDb, userId: string, now: Date): Promise<Shown[]> {
  const shown: Shown[] = [];
  for (const row of historyRows(await db.outbox.toArray(), userId, now, await db.reviewOutcomes.toArray())) {
    shown.push({ ...row, machine: await machineCode(db, row), thumbnail: await thumbnailUrl(db, row) });
  }

  return shown;
}

/**
 * "My history" (US-P2-FO-06 AC1): the operator's entries of the last 14 days as this tablet signed them, with where
 * each stands (to send, received with what the controller will check, refused with the reason) and the meter photo's
 * thumbnail, plus a start left unsigned. A start the server refused can be signed again from its values (AC2 for the
 * refusals the tablet knows; the controller's come with P2.8).
 */
export function History({ db, session, now, onBack, onStart }: {
  db: KarryOfflineDb; session: Session; now: () => Date; onBack: () => void; onStart: () => void;
}) {
  const { t } = useTranslation();
  const [rows, setRows] = useState<Shown[] | null>(null);
  const [draft, setDraft] = useState(false);

  useEffect(() => {
    const screen = { open: true };
    void (async () => {
      const shown = await shownRows(db, session.userId, now());
      const left = await readDraft(db, session.userId, "start", now());
      if (screen.open) {
        setRows(shown);
        setDraft(left !== null);
      }
    })();
    return () => { screen.open = false; };
    // Read once when the screen opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [db, session.userId]);

  const again = async (row: HistoryRow) => {
    if (row.start) {
      await saveDraft(db, { operatorId: session.userId, form: "start" }, {
        machineId: row.start.assetId, value: row.start.startValue, fuel: row.start.fuelStartPercent, remarks: row.start.remarks, photo: null,
      }, now());
      onStart();
    }
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <header className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" onClick={onBack} aria-label={t("field.machines.back")}>
          <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
        </Button>
        <h1 className="flex-1 text-3xl font-bold">{t("field.history.title")}</h1>
        <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
      </header>
      <p className="text-text-muted">{t("field.history.scope", { days: historyDays })}</p>

      {draft && <DraftNotice onContinue={onStart} />}

      {rows?.length === 0 && !draft && <p>{t("field.history.empty")}</p>}
      <ul className="flex flex-col gap-3">
        {rows?.map((row) => <HistoryItem key={row.entryId} row={row} onAgain={() => { void again(row); }} />)}
      </ul>
    </div>
  );
}

/** A start the server refused, with nothing signed after it, can be signed again from its values. */
const canSignAgain = (row: HistoryRow) => row.status === "rejected" && row.start && !row.endedAt;

/** A start left unsigned on this tablet, to continue. */
function DraftNotice({ onContinue }: { onContinue: () => void }) {
  const { t } = useTranslation();
  return (
    <section aria-label={t("field.history.draft")} className="flex flex-wrap items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-4">
      <FilePen aria-hidden className="size-6" />
      <p className="flex-1 font-medium">{t("field.history.draft")}</p>
      <Button onClick={onContinue}>{t("field.history.continue")}</Button>
    </section>
  );
}

function HistoryItem({ row, onAgain }: { row: Shown; onAgain: () => void }) {
  const { t } = useTranslation();
  return (
    <li className="flex gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4">
      {row.thumbnail && <img src={row.thumbnail} alt={t("field.history.photo")} className="size-20 rounded-lg object-cover" />}
      <div className="flex flex-1 flex-col gap-1">
        <div className="flex flex-wrap items-center gap-2">
          <span className="font-mono text-lg font-bold">{row.machine}</span>
          <StatusChip status={chip[row.status]}>{t(`field.history.status.${row.status}`)}</StatusChip>
        </div>
        <Readings row={row} />
        {row.flags.map((flag) => <p key={flag} className="text-warning">{flagKeys[flag] ? t(flagKeys[flag]) : flag}</p>)}
        <Refusal row={row} />
        {canSignAgain(row) && (
          <Button variant="secondary" onClick={onAgain}>{t("field.history.again")}</Button>
        )}
      </div>
    </li>
  );
}

function deltaOf(row: HistoryRow): string | null {
  const start = meterTenths(row.startValue);
  const end = meterTenths(row.endValue);
  return start === null || end === null ? null : `${end < start ? "-" : ""}${meterText(Math.abs(end - start))}`;
}

/** The start and the end as signed, and Δ once both are known. */
function Readings({ row }: { row: HistoryRow }) {
  const { t } = useTranslation();
  const delta = deltaOf(row);
  return (
    <>
      {row.startedAt && <p>{t("field.history.started", { at: new Date(row.startedAt), value: row.startValue ?? "" })}</p>}
      {row.endedAt && <p>{t("field.history.ended", { at: new Date(row.endedAt), value: row.endValue ?? "" })}</p>}
      {delta !== null && <p className="font-semibold">{t("field.history.delta", { delta })}</p>}
    </>
  );
}

/** Why the server refused the entry when it arrived, or the controller at review. */
function Refusal({ row }: { row: HistoryRow }) {
  if (row.status === "rejected") {
    return <ServerRefusal code={row.code} />;
  }

  if (row.status === "refused" && row.review) {
    return <ReviewRefusal review={row.review} />;
  }

  return null;
}

function ServerRefusal({ code }: { code: HistoryRow["code"] }) {
  const { t } = useTranslation();
  const known = code && code in refusalReasons;
  return <p className="font-medium text-danger">{known ? t(refusalReasons[code] ?? "") : t("field.outbox.reason.other", { code: code ?? "?" })}</p>;
}

function ReviewRefusal({ review }: { review: NonNullable<HistoryRow["review"]> }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col gap-1 font-medium text-danger">
      <p>{t(`field.history.reason.${review.reasonCode ?? "other"}`, { defaultValue: t("field.history.reason.other") })}</p>
      {review.comment && <p className="font-normal">{t("field.history.comment", { comment: review.comment })}</p>}
    </div>
  );
}
