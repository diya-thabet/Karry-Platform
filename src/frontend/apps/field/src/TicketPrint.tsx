import { useState } from "react";
import { createPortal, flushSync } from "react-dom";
import { Printer } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { DeskTicketRecord } from "@karry/offline";
import { Button } from "@karry/ui";
import { ticketNumberText } from "./deskTickets";
import { minorUnits } from "./priceRules";
import { printWithPage, type PrintFormat } from "./printing";

function Line({ label, value }: { label: string; value: string }) {
  return (
    <div className="ticket-line">
      <dt>{label}</dt>
      <dd>{value}</dd>
    </div>
  );
}

/** Numbers and dates of a ticket in the person's language. */
function useTicketFormat() {
  const { i18n } = useTranslation();
  const locale = intlLocale(i18n.language);
  return {
    kg: (value: string | number) => new Intl.NumberFormat(locale).format(Number(value)),
    tonnes: (kg: number) => new Intl.NumberFormat(locale, { minimumFractionDigits: 3, maximumFractionDigits: 3 }).format(kg / 1000),
    money: (value: string, digits: number) => new Intl.NumberFormat(locale, { minimumFractionDigits: digits, maximumFractionDigits: 4 }).format(Number(value)),
    when: (at: string) => new Intl.DateTimeFormat(locale, { dateStyle: "short", timeStyle: "short" }).format(new Date(at)),
  };
}

/** The price lines, only on a copy that kept a price (the weighmaster who signed may read it). */
function PriceLines({ price }: { price: NonNullable<DeskTicketRecord["price"]> }) {
  const { t } = useTranslation();
  const format = useTicketFormat();
  const { currency } = price;
  return (
    <dl>
      <Line label={t("field.ticket.unitPrice")} value={`${format.money(price.unitPrice, 0)} ${currency}/${t(`field.desk.unit.${price.saleUnit}`)}`} />
      {price.amount !== null && <Line label={t("field.ticket.amount")} value={`${format.money(price.amount, minorUnits(currency))} ${currency}`} />}
    </dl>
  );
}

/** What only some tickets carry: the price (if the copy kept one) and the flags for review. */
function TicketExtras({ ticket }: { ticket: DeskTicketRecord }) {
  const { t } = useTranslation();
  const flags = ticket.flags.map((flag) => t(`field.desk.flag.${flag}`)).join(", ");
  return (
    <>
      {ticket.price && <PriceLines price={ticket.price} />}
      {flags && <p>{t("field.desk.flagged")} {flags}</p>}
      {ticket.customerSigned && <p>{t("field.ticket.customerSigned")}</p>}
    </>
  );
}

/**
 * The printed ticket (P3.5 slice 7, ADR-0045 §13): its number (or provisional number), the truck, the parties, both
 * weighings, the net, the price if the copy has one, the flags and the weighmaster. The QR to verify it is on the server's
 * PDF, once synchronised. Hidden on screen; the print CSS shows only it.
 */
export function TicketSheet({ ticket, format }: { ticket: DeskTicketRecord; format: PrintFormat }) {
  const { t } = useTranslation();
  const f = useTicketFormat();
  const key = "number" in ticket.number ? "field.ticket.number" : "field.ticket.provisional";
  const number = t(key, { number: ticketNumberText(ticket.number) });
  return (
    <article className="ticket-print" data-format={format} aria-label={t("field.ticket.title")}>
      <h1>{t("field.ticket.title")}</h1>
      <p className="ticket-number">{number}</p>
      <dl>
        <Line label={t("field.ticket.date")} value={f.when(ticket.second.at)} />
        <Line label={t("field.desk.plate")} value={ticket.plate} />
        <Line label={t("field.desk.direction")} value={t(`field.desk.direction.${ticket.direction}`)} />
        <Line label={t("field.desk.customer")} value={ticket.customer ?? t("field.desk.noCustomer")} />
        <Line label={t("field.desk.product")} value={ticket.product} />
        {ticket.driver && <Line label={t("field.ticket.driver")} value={ticket.driver} />}
        <Line label={t("field.ticket.first")} value={t("field.ticket.weighing", { value: f.kg(ticket.first.kg), at: f.when(ticket.first.at) })} />
        <Line label={t("field.ticket.second")} value={t("field.ticket.weighing", { value: f.kg(ticket.second.kg), at: f.when(ticket.second.at) })} />
        <Line label={t("field.ticket.net")} value={t("field.ticket.netValue", { value: f.kg(ticket.netKg), tonnes: f.tonnes(ticket.netKg) })} />
      </dl>
      <TicketExtras ticket={ticket} />
      <p>{t("field.ticket.weighmaster", { name: ticket.weighmaster })}</p>
      <p className="ticket-note">{t("field.ticket.qrLater")}</p>
      <p className="ticket-id">{ticket.id}</p>
    </article>
  );
}

/**
 * Prints a ticket on A5 or an 80 mm roll: the sheet is rendered for the print (synchronously, before the browser's
 * print dialog), then removed.
 */
export function PrintButtons({ ticket }: { ticket: DeskTicketRecord }) {
  const { t } = useTranslation();
  const [format, setFormat] = useState<PrintFormat | null>(null);
  const print = (chosen: PrintFormat) => {
    flushSync(() => { setFormat(chosen); });
    printWithPage(chosen);
    setFormat(null);
  };

  return (
    <div className="flex flex-wrap gap-2">
      <Button variant="secondary" onClick={() => { print("a5"); }}>
        <Printer aria-hidden className="size-5" />
        {t("field.ticket.printA5")}
      </Button>
      <Button variant="secondary" onClick={() => { print("80mm"); }}>
        <Printer aria-hidden className="size-5" />
        {t("field.ticket.print80")}
      </Button>
      {format && createPortal(<TicketSheet ticket={ticket} format={format} />, document.body)}
    </div>
  );
}
