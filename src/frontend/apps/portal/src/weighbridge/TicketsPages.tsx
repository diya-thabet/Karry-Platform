import { useMutation } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState, type ReactNode } from "react";
import { FileDown, SearchX, Undo2 } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, MaskedValue, PageHeader, PageSkeleton, SelectField, StatusChip, TextField, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { saveFile } from "../imports/api";
import { useCustomers, useProducts } from "../sales/api";
import { todayIn, useSites, type Site } from "../sites/api";
import { Trail } from "../shell/Trail";
import { useTrucks } from "./api";
import { DayCloseCard } from "./DayCloseCard";
import { TicketExportCard } from "./TicketExportCard";
import { reversalChip, reversedTickets, useReversals, type Reversal } from "./reversals";
import { dayTotals, TicketPdfPermission, ticketNumber, useTicket, useTickets, type Ticket } from "./tickets";

const link = "font-semibold text-primary underline-offset-4 hover:underline";
/** Every customer or product (a select cannot hold an empty value). */
const any = "any";

/** A record's code by its ID, or the dash when it is not (yet) known. */
const codeOf = (items: { id: string; code: string }[] | undefined, id: string) => items?.find((item) => item.id === id)?.code ?? "—";

/** How the page writes numbers and times in the person's language. */
function useFormats() {
  const { i18n } = useTranslation();
  const locale = intlLocale(i18n.language);
  const number = (digits: number) => new Intl.NumberFormat(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });
  return {
    tonnes: (value: number | string) => number(3).format(Number(value)),
    kg: (value: number | string) => number(0).format(Number(value)),
    money: (value: number | string, currency: string) => new Intl.NumberFormat(locale, { style: "currency", currency }).format(Number(value)),
    time: (value: string, timeZone: string) => new Intl.DateTimeFormat(locale, { timeStyle: "short", timeZone }).format(new Date(value)),
    dateTime: (value: string, timeZone: string) => new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short", timeZone }).format(new Date(value)),
  };
}

/** How the page names a ticket's customer, product and truck. */
function useNames() {
  const customers = useCustomers();
  const products = useProducts(true);
  const trucks = useTrucks();
  const customerOf = (id: string) => customers.data?.find((c) => c.id === id);
  return {
    customer: (id: string | null | undefined) => (id ? codeOf(customers.data, id) : null),
    customerName: (id: string) => {
      const found = customerOf(id);
      return found ? `${found.code} · ${found.legalName}` : "—";
    },
    product: (id: string) => codeOf(products.data, id),
    plate: (id: string) => trucks.data?.find((truck) => truck.id === id)?.plate ?? "—",
  };
}

/** Everything the pages write: numbers, times and names. */
function useShown() {
  return { ...useFormats(), ...useNames() };
}

/** The ticket's amount, or the masked mark for a role that may not read prices. */
function Amount({ ticket }: { ticket: Ticket }) {
  const { t } = useTranslation();
  const shown = useShown();
  return ticket.amount === null || ticket.amount === undefined ? <MaskedValue label={t("portal.tickets.masked")} /> : <>{shown.money(ticket.amount, ticket.currency)}</>;
}

/** The filters of the list: the site, its day, a customer and a product. */
function Filters({ sites, filter, change }: {
  sites: Site[]; filter: { siteId: string; day: string; customerId: string; productId: string }; change: (next: Partial<typeof filter>) => void;
}) {
  const { t } = useTranslation();
  const customers = useCustomers();
  const products = useProducts(true);
  return (
    <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SelectField label={t("portal.tickets.site")} value={filter.siteId}
        options={sites.map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))}
        onValueChange={(siteId) => { change({ siteId }); }} />
      <TextField type="date" label={t("portal.tickets.day")} value={filter.day} onChange={(event) => { change({ day: event.currentTarget.value }); }} />
      <SelectField label={t("portal.tickets.customer")} value={filter.customerId || any}
        options={[{ value: any, label: t("portal.tickets.anyCustomer") }, ...(customers.data ?? []).map((c) => ({ value: c.id, label: `${c.code} · ${c.legalName}` }))]}
        onValueChange={(value) => { change({ customerId: value === any ? "" : value }); }} />
      <SelectField label={t("portal.tickets.product")} value={filter.productId || any}
        options={[{ value: any, label: t("portal.tickets.anyProduct") }, ...(products.data ?? []).map((p) => ({ value: p.id, label: `${p.code} · ${p.name}` }))]}
        onValueChange={(value) => { change({ productId: value === any ? "" : value }); }} />
    </div>
  );
}

/**
 * The company's scale tickets (P3.6 slice 1, ADR-0051): a site's day on the site's clock, by customer and product, with
 * the day's count and tonnes; each ticket opens on its own page.
 */
export function TicketsPage() {
  const { t } = useTranslation();
  const sites = useSites();
  const active = (sites.data ?? []).filter((s) => s.status === "active");
  const [chosen, setChosen] = useState<{ siteId?: string; day?: string; customerId: string; productId: string }>({ customerId: "", productId: "" });
  const site = active.find((s) => s.id === chosen.siteId) ?? active[0];
  const timeZone = site?.timeZone ?? "UTC";
  const filter = { siteId: site?.id ?? "", day: chosen.day ?? todayIn(timeZone), customerId: chosen.customerId, productId: chosen.productId };
  const tickets = useTickets({ ...filter, timeZone });
  const reversals = useReversals({ siteId: filter.siteId }, filter.siteId !== "");
  const reversalOf = latestReversals(reversals.data ?? []);
  const shown = useShown();
  const totals = dayTotals(tickets.data ?? [], reversedTickets(reversals.data ?? []));

  return (
    <div className="flex flex-col gap-6">
      <PageHeader title={t("portal.tickets.title")} description={t("portal.tickets.description")} actions={<ReversalsLink />} />
      <DayCloseCard filter={{ ...filter, timeZone }} reversals={reversals.data ?? []} />
      <Card>
        <div className="flex flex-col gap-4">
          <Filters sites={active} filter={filter} change={(next) => { setChosen((current) => ({ ...current, ...next })); }} />
          {tickets.data && tickets.data.length > 0 && (
            <p role="status" className="font-medium">{t("portal.tickets.totals", { count: totals.count, tonnes: shown.tonnes(totals.tonnes) })}</p>
          )}
          <DataTable<Ticket>
            caption={t("portal.tickets.title")}
            rows={tickets.data ?? []}
            rowKey={(ticket) => ticket.id}
            loading={tickets.isPending && filter.siteId !== ""}
            empty={<EmptyState title={t("portal.tickets.empty")} />}
            columns={[
              {
                key: "number", header: t("portal.tickets.number"),
                cell: (ticket) => <Link to="/weighbridge/tickets/$ticketId" params={{ ticketId: ticket.id }} className={link} translate="no">{ticketNumber(ticket)}</Link>,
              },
              { key: "time", header: t("portal.tickets.time"), cell: (ticket) => shown.time(ticket.issuedAt, timeZone) },
              { key: "truck", header: t("portal.tickets.truck"), cell: (ticket) => <span translate="no">{shown.plate(ticket.truckId)}</span> },
              { key: "customer", header: t("portal.tickets.customer"), cell: (ticket) => shown.customer(ticket.customerId) ?? t("portal.tickets.noCustomer") },
              { key: "product", header: t("portal.tickets.product"), cell: (ticket) => shown.product(ticket.productId) },
              { key: "net", header: t("portal.tickets.net"), cell: (ticket) => t("portal.tickets.tonnesValue", { value: shown.tonnes(ticket.tonnes) }) },
              { key: "amount", header: t("portal.tickets.amount"), cell: (ticket) => <Amount ticket={ticket} /> },
              { key: "reversal", header: t("portal.tickets.reversal"), cell: (ticket) => <ReversalChip reversal={reversalOf.get(ticket.id)} /> },
              {
                key: "flags", header: t("portal.tickets.flags"),
                cell: (ticket) => ticket.flags.length > 0 && <StatusChip status="warning">{t("portal.tickets.flagCount", { count: ticket.flags.length })}</StatusChip>,
              },
            ]}
          />
        </div>
      </Card>
      <TicketExportCard siteId={filter.siteId} today={todayIn(timeZone)} />
    </div>
  );
}

/** Each ticket's latest reversal (a declined one may be followed by another), by ticket. */
function latestReversals(reversals: Reversal[]): Map<string, Reversal> {
  const latest = new Map<string, Reversal>();
  for (const reversal of reversals) {
    const held = latest.get(reversal.ticketId);
    if (!held || held.requestedAt < reversal.requestedAt) {
      latest.set(reversal.ticketId, reversal);
    }
  }

  return latest;
}

/** A ticket's reversal state in the list: none, waiting for a controller, effective or declined. */
function ReversalChip({ reversal }: { reversal: Reversal | undefined }) {
  const { t } = useTranslation();
  return reversal ? <StatusChip status={reversalChip[reversal.status] ?? "pending"}>{t(`portal.reversals.state.${reversal.status}`)}</StatusChip> : null;
}

/** The way to the reversals waiting for a controller. */
function ReversalsLink() {
  const { t } = useTranslation();
  return (
    <Link to="/weighbridge/reversals" className="inline-flex items-center gap-2 rounded-lg border border-border px-4 py-2 font-medium hover:bg-surface-muted">
      <Undo2 aria-hidden className="size-4" />
      {t("portal.reversals.title")}
    </Link>
  );
}

/**
 * The ticket's reversal (ADR-0051 §3): the ticket never changes; its reversal is read beside it. Pending: it still counts
 * until a controller decides; effective: "Reversed", it and its reversal weigh nothing; declined: it stands, and why.
 */
function ReversalCard({ ticketId, timeZone }: { ticketId: string; timeZone: string }) {
  const { t } = useTranslation();
  const shown = useShown();
  const reversals = useReversals({ ticketId });
  const reversal = latestReversals(reversals.data ?? []).get(ticketId);
  if (!reversal) {
    return null;
  }

  const decided = reversal.decidedAt ? shown.dateTime(reversal.decidedAt, timeZone) : "";
  return (
    <Card>
      <div className="flex flex-col gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="text-lg font-semibold">{t("portal.tickets.reversal")}</h2>
          <ReversalChip reversal={reversal} />
        </div>
        <p>{t(`portal.reversals.summary.${reversal.status}`, { reason: reversal.reason, at: decided, declineReason: reversal.declineReason ?? "" })}</p>
        {reversal.status === "pending" && <Link to="/weighbridge/reversals" className={link}>{t("portal.reversals.toDecide")}</Link>}
      </div>
    </Card>
  );
}

/** A print of the ticket (ADR-0044 §5) or of its delivery note without the price (ADR-0051 §4), on A5 or an 80 mm roll. */
interface Printed { document: "ticket" | "note"; format: "a5" | "80mm" }

const printed: Printed[] = (["ticket", "note"] as const).flatMap((document) => (["a5", "80mm"] as const).map((format) => ({ document, format })));

const pdfPaths = { ticket: "/api/v1/documents/scale-tickets/{ticketId}", note: "/api/v1/documents/delivery-notes/{ticketId}" } as const;

const fileStart = { ticket: "ticket", note: "delivery-note" } as const;

/** Issues and downloads the ticket's PDF or its delivery note; each click is a new document with its QR. */
function TicketPdf({ ticket }: { ticket: Ticket }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const toast = useToast();
  const issued = useMutation({
    mutationFn: async ({ document, format }: Printed) => (await api.GET(pdfPaths[document], {
      params: { path: { ticketId: ticket.id }, query: { format, language: i18n.language } },
      parseAs: "blob",
    })).data,
    onSuccess: (pdf, { document }) => {
      if (pdf) {
        saveFile(pdf, `${fileStart[document]}-${ticketNumber(ticket)}.pdf`);
        toast({ status: "ok", title: t(`portal.tickets.issued.${document}`) });
      }
    },
  });

  if (!can(TicketPdfPermission)) {
    return null;
  }

  return (
    <div className="flex flex-wrap gap-2">
      {printed.map((print) => (
        <Button key={`${print.document}-${print.format}`} variant="secondary" loading={issued.isPending && issued.variables === print}
          onClick={() => { issued.mutate(print); }}>
          <FileDown aria-hidden className="size-4" />
          {t(`portal.tickets.pdf.${print.document}.${print.format}`)}
        </Button>
      ))}
    </div>
  );
}

/** A labelled value of the ticket's page. */
function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col">
      <dt className="text-sm text-text-muted">{label}</dt>
      <dd className="font-medium">{children}</dd>
    </div>
  );
}

/** The ticket's weighings and quantities. */
function Weighing({ ticket, timeZone }: { ticket: Ticket; timeZone: string }) {
  const { t } = useTranslation();
  const shown = useShown();
  const pass = (p: Ticket["firstPass"]) => t("portal.tickets.passValue", { kg: shown.kg(p.kg), at: shown.dateTime(p.at, timeZone) });
  return (
    <Card>
      <h2 className="mb-3 text-lg font-semibold">{t("portal.tickets.weighing")}</h2>
      <dl className="grid gap-3 sm:grid-cols-2">
        <Fact label={t("portal.tickets.firstPass")}>{pass(ticket.firstPass)}</Fact>
        <Fact label={t("portal.tickets.secondPass")}>{pass(ticket.secondPass)}</Fact>
        <Fact label={t("portal.tickets.netKg")}>{t("portal.tickets.kgValue", { value: shown.kg(ticket.netKg) })}</Fact>
        <Fact label={t("portal.tickets.net")}>{t("portal.tickets.tonnesValue", { value: shown.tonnes(ticket.tonnes) })}</Fact>
        {ticket.cubicMetresLoose !== null && ticket.cubicMetresLoose !== undefined && (
          <Fact label={t("portal.tickets.volume")}>{t("portal.tickets.m3Value", { value: shown.tonnes(ticket.cubicMetresLoose) })}</Fact>
        )}
      </dl>
    </Card>
  );
}

/** Says the number a ticket had offline, once it has its final one. */
const provisionalNote = (ticket: Ticket) => (ticket.number !== null && ticket.number !== undefined ? ticket.provisionalNumber : null);

/** The ticket's site, direction, truck, driver, customer, product, amount and the customer's signature. */
function Parties({ ticket, site }: { ticket: Ticket; site: Site | undefined }) {
  const { t } = useTranslation();
  const shown = useShown();
  const customer = ticket.customerId ? shown.customerName(ticket.customerId) : t("portal.tickets.noCustomer");
  return (
    <Card>
      <dl className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
        <Fact label={t("portal.tickets.site")}>{site ? `${site.code} · ${site.name}` : "—"}</Fact>
        <Fact label={t("portal.tickets.direction")}>{t(`portal.tickets.direction.${ticket.direction}`, { defaultValue: ticket.direction })}</Fact>
        <Fact label={t("portal.tickets.truck")}><span translate="no">{shown.plate(ticket.truckId)}</span></Fact>
        <Fact label={t("portal.tickets.driver")}>{ticket.driver ?? "—"}</Fact>
        <Fact label={t("portal.tickets.customer")}>{customer}</Fact>
        <Fact label={t("portal.tickets.product")}>{shown.product(ticket.productId)}</Fact>
        <Fact label={t("portal.tickets.amount")}><Amount ticket={ticket} /></Fact>
        <Fact label={t("portal.tickets.customerSignature")}>{t(ticket.customerSignature ? "portal.tickets.signed" : "portal.tickets.notSigned")}</Fact>
      </dl>
    </Card>
  );
}

/** The flags the ticket carries from issue, each named. */
function Flags({ flags }: { flags: string[] }) {
  const { t } = useTranslation();
  if (flags.length === 0) {
    return null;
  }

  return (
    <Card>
      <h2 className="mb-3 text-lg font-semibold">{t("portal.tickets.flags")}</h2>
      <ul className="flex flex-wrap gap-2">
        {flags.map((flag) => <li key={flag}><StatusChip status="warning">{t(`portal.tickets.flag.${flag}`, { defaultValue: flag })}</StatusChip></li>)}
      </ul>
    </Card>
  );
}

/** A ticket (ADR-0044): its parties, its two passes, the net, the frozen price and its flags; its PDF. */
export function TicketPage({ ticketId }: { ticketId: string }) {
  const { t } = useTranslation();
  const sites = useSites(true);
  const ticket = useTicket(ticketId);

  if (ticket.isPending) {
    return <PageSkeleton />;
  }

  if (!ticket.data) {
    return <EmptyState icon={SearchX} title={t("portal.notFound")} />;
  }

  const found = ticket.data;
  const site = sites.data?.find((s) => s.id === found.siteId);
  const provisional = provisionalNote(found);
  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/weighbridge", label: t("portal.tickets.title") }]} />}
        title={t("portal.tickets.ticketTitle", { number: ticketNumber(found) })}
        description={provisional ? t("portal.tickets.wasProvisional", { number: provisional }) : undefined}
        actions={<TicketPdf ticket={found} />}
      />
      <Parties ticket={found} site={site} />
      <ReversalCard ticketId={found.id} timeZone={site?.timeZone ?? "UTC"} />
      <Weighing ticket={found} timeZone={site?.timeZone ?? "UTC"} />
      <Flags flags={found.flags} />
    </div>
  );
}
