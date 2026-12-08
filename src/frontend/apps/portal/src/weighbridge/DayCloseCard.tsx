import { useMutation } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { FileDown } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, StatusChip, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { saveFile } from "../imports/api";
import { sinceClose, useDayClose, type DayClose } from "./close";
import type { Reversal } from "./reversals";
import { TicketPdfPermission, ticketNumber, useTickets, type Ticket, type TicketFilter } from "./tickets";

const link = "font-semibold text-primary underline-offset-4 hover:underline";

/** Issues and downloads the close's PDF; each click is a new document with its QR. */
function ClosePdf({ close, day }: { close: DayClose; day: string }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const toast = useToast();
  const issued = useMutation({
    mutationFn: async (format: "a5" | "80mm") => (await api.GET("/api/v1/documents/daily-closes/{closeId}", {
      params: { path: { closeId: close.id }, query: { format, language: i18n.language } },
      parseAs: "blob",
    })).data,
    onSuccess: (pdf) => {
      if (pdf) {
        saveFile(pdf, `daily-close-${day}.pdf`);
        toast({ status: "ok", title: t("portal.close.issued") });
      }
    },
  });

  if (!can(TicketPdfPermission)) {
    return null;
  }

  return (
    <div className="flex flex-wrap gap-2">
      {(["a5", "80mm"] as const).map((format) => (
        <Button key={format} variant="secondary" loading={issued.isPending && issued.variables === format} onClick={() => { issued.mutate(format); }}>
          <FileDown aria-hidden className="size-4" />
          {t(`portal.close.pdf.${format}`)}
        </Button>
      ))}
    </div>
  );
}

/** A list of tickets by number, under a title; nothing when there is none. */
function Since({ title, tickets }: { title: string; tickets: Ticket[] }) {
  if (tickets.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col gap-1">
      <h3 className="font-semibold">{title}</h3>
      <ul className="flex flex-wrap gap-3">
        {tickets.map((ticket) => (
          <li key={ticket.id}>
            <Link to="/weighbridge/tickets/$ticketId" params={{ ticketId: ticket.id }} className={link} translate="no">{ticketNumber(ticket)}</Link>
          </li>
        ))}
      </ul>
    </div>
  );
}

/**
 * The daily close of the chosen site and day (P3.6 slice 9d, ADR-0051 §6): the signed count and tonnes, its PDF, and what
 * came after it. Nothing while the day is open. The day's tickets are read whole, whatever the list is filtered by.
 */
export function DayCloseCard({ filter, reversals }: { filter: TicketFilter; reversals: Reversal[] }) {
  const { t, i18n } = useTranslation();
  const close = useDayClose(filter.siteId, filter.day).data;
  const tickets = useTickets({ ...filter, customerId: "", productId: "" }).data ?? [];
  if (!close) {
    return null;
  }

  const locale = intlLocale(i18n.language);
  const when = new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short", timeZone: filter.timeZone }).format(new Date(close.closedAt));
  const tonnes = new Intl.NumberFormat(locale, { minimumFractionDigits: 3, maximumFractionDigits: 3 }).format(Number(close.totals.netKg) / 1000);
  const { late, reversed } = sinceClose(close, tickets, reversals);
  return (
    <Card>
      <section aria-label={t("portal.close.title")} className="flex flex-col gap-3">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="text-xl font-semibold">{t("portal.close.title")}</h2>
          <StatusChip status="ok">{t("portal.close.closedAt", { at: when })}</StatusChip>
        </div>
        <p>{t("portal.close.totals", { count: Number(close.totals.tickets), tonnes })}</p>
        <Since title={t("portal.close.late")} tickets={late} />
        <Since title={t("portal.close.reversedSince")} tickets={reversed} />
        <ClosePdf close={close} day={filter.day} />
      </section>
    </Card>
  );
}
