import { useEffect, useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { watchQuery, type KarryOfflineDb, type OutboxStatus } from "@karry/offline";
import { StatusChip, type Status } from "@karry/ui";
import { recentTickets, ticketNumberText, type RecentTicket } from "./deskTickets";
import { PrintButtons } from "./TicketPrint";

const chip: Record<OutboxStatus, Status> = { pending: "pending", waiting: "pending", confirmed: "ok", rejected: "error" };

function RecentRow({ row }: { row: RecentTicket }) {
  const { t, i18n } = useTranslation();
  const { ticket, status, code } = row;
  const kg = new Intl.NumberFormat(intlLocale(i18n.language)).format(ticket.netKg);
  return (
    <li className="flex flex-col gap-2 border-b border-border py-3 last:border-b-0">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-mono" translate="no">{t("field.desk.recentLine", { number: ticketNumberText(ticket.number), plate: ticket.plate, value: kg })}</span>
        <StatusChip status={chip[status]}>{t(`field.desk.ticketState.${status}`, { code: code ?? "" })}</StatusChip>
      </div>
      <PrintButtons ticket={ticket} />
    </li>
  );
}

/**
 * The tickets this desk signed last (P3.5 slice 7, ADR-0045 §13), newest first, each with where its command stands and
 * its print buttons: a reprint works offline, from the copy kept at signing.
 */
export function RecentTickets({ db }: { db: KarryOfflineDb }) {
  const { t } = useTranslation();
  const [rows, setRows] = useState<RecentTicket[]>([]);
  useEffect(() => watchQuery(() => recentTickets(db), setRows), [db]);
  return (
    <section aria-label={t("field.desk.recent")} className="flex flex-col gap-2 rounded-xl border-[length:var(--karry-border-width)] border-border bg-surface p-4">
      <h2 className="text-xl font-semibold">{t("field.desk.recent")}</h2>
      {rows.length === 0
        ? <p className="text-text-muted">{t("field.desk.noRecent")}</p>
        : <ul>{rows.map((row) => <RecentRow key={row.ticket.id} row={row} />)}</ul>}
    </section>
  );
}
