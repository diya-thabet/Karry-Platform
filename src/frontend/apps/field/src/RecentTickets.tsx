import { useEffect, useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { watchQuery, type OutboxStatus } from "@karry/offline";
import { StatusChip, type Status } from "@karry/ui";
import { recentTickets, ticketNumberText, type RecentTicket } from "./deskTickets";
import { deskTiming, targetSeconds } from "./deskTiming";
import { ReverseTicket, type CorrectTicket } from "./TicketReversal";
import type { DeskSigning } from "./signTicket";
import { PrintButtons } from "./TicketPrint";

const chip: Record<OutboxStatus, Status> = { pending: "pending", waiting: "pending", confirmed: "ok", rejected: "error" };

function RecentRow({ row, signing, onCorrect }: { row: RecentTicket; signing: DeskSigning; onCorrect: CorrectTicket }) {
  const { t, i18n } = useTranslation();
  const { ticket, status, code } = row;
  const kg = new Intl.NumberFormat(intlLocale(i18n.language)).format(ticket.netKg);
  return (
    <li className="flex flex-col gap-2 border-b border-border py-3 last:border-b-0">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-mono" translate="no">{t("field.desk.recentLine", { number: ticketNumberText(ticket.number), plate: ticket.plate, value: kg })}</span>
        <StatusChip status={chip[status]}>{t(`field.desk.ticketState.${status}`, { code: code ?? "" })}</StatusChip>
      </div>
      {ticket.deskTime && <p className="text-sm text-text-muted">{t("field.desk.rowTime", { seconds: Math.round(ticket.deskTime.ms / 1000) })}</p>}
      <PrintButtons ticket={ticket} />
      <ReverseTicket signing={signing} row={row} onCorrect={onCorrect} />
    </li>
  );
}

/**
 * How long the trucks of the listed tickets took at the desk (P3.5 slice 10, TC-P3-WB-020): the median against the
 * target, then online and offline apart. Nothing while no ticket was measured.
 */
function TimingSummary({ rows }: { rows: RecentTicket[] }) {
  const { t } = useTranslation();
  const timing = deskTiming(rows.map((row) => row.ticket));
  if (!timing.all) {
    return null;
  }

  const { online, offline } = timing;
  return (
    <div aria-label={t("field.desk.timingTitle")} role="group" className="flex flex-col gap-1 rounded-lg bg-surface-muted p-3">
      <p className="font-medium">{t("field.desk.timing", { count: timing.all.count, median: timing.all.medianSeconds, within: timing.all.withinTarget, target: targetSeconds })}</p>
      {online && <p className="text-sm">{t("field.desk.timingOnline", { count: online.count, median: online.medianSeconds })}</p>}
      {offline && <p className="text-sm">{t("field.desk.timingOffline", { count: offline.count, median: offline.medianSeconds })}</p>}
    </div>
  );
}

/**
 * The tickets this desk signed last (P3.5 slice 7, ADR-0045 §13), newest first, each with where its command stands and
 * its print buttons: a reprint works offline, from the copy kept at signing; and its reversal (P3.6), asked for here,
 * with the corrected ticket once a controller countersigned it.
 */
export function RecentTickets({ signing, onCorrect }: { signing: DeskSigning; onCorrect: CorrectTicket }) {
  const { t } = useTranslation();
  const { db } = signing;
  const [rows, setRows] = useState<RecentTicket[]>([]);
  useEffect(() => watchQuery(() => recentTickets(db), setRows), [db]);
  return (
    <section aria-label={t("field.desk.recent")} className="flex flex-col gap-2 rounded-xl border-[length:var(--karry-border-width)] border-border bg-surface p-4">
      <h2 className="text-xl font-semibold">{t("field.desk.recent")}</h2>
      {rows.length === 0
        ? <p className="text-text-muted">{t("field.desk.noRecent")}</p>
        : (
            <>
              <TimingSummary rows={rows} />
              <ul>{rows.map((row) => <RecentRow key={row.ticket.id} row={row} signing={signing} onCorrect={onCorrect} />)}</ul>
            </>
          )}
    </section>
  );
}
