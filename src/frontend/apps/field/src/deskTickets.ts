import type { CustomerRow, DeskTicketRecord, KarryOfflineDb, OpenTruckRecord, OutboxStatus, ProductRow, ReversalRow } from "@karry/offline";
import { loadPriceData, pricing, type DeskPricing } from "./deskPrices";
import type { TicketNumber } from "./numberingRules";
import type { TicketCheck } from "./passTwoRules";

/** Who prints: the desk's database and the weighmaster who signed (their ID for the price rule, their name for the ticket). */
export interface PrintSource { db: KarryOfflineDb; userId: string; weighmaster: string }

/** What was just signed: the open truck, its customer, the check of its weights. */
export interface SignedSale { open: OpenTruckRecord; customer: CustomerRow | null; check: TicketCheck }

/**
 * The signed ticket's own facts: its ID, its command, its number, the second pass's weight, when it was signed and
 * whether the customer or driver signed too.
 */
export interface SignedFacts { ticketId: string; commandId: string; number: TicketNumber; secondKg: string; signedAt: Date; customerSigned: boolean }

/** A ticket's number as the desk shows it: its number, or its provisional number until the server gives one. */
export function ticketNumberText(number: TicketNumber): string {
  return "number" in number ? String(number.number) : number.provisionalNumber;
}

/** How many signed tickets the desk lists for a reprint. */
export const recentLimit = 20;

const partyNames = (product: ProductRow | undefined, customer: CustomerRow | null, productId: string) => ({
  product: product ? `${product.code} · ${product.name}` : productId,
  customer: customer ? `${customer.code} · ${customer.legalName}` : null,
});

const priceOf = (priced: DeskPricing | null) =>
  priced ? { unitPrice: priced.price.unitPrice, currency: priced.price.version.currency, saleUnit: priced.saleUnit, amount: priced.amount } : null;

/**
 * Keeps the print copy of a ticket just signed (P3.5 slice 7, ADR-0045 §13): what the printed ticket shows, frozen at
 * signing, with the price only when the weighmaster may read it (`fieldAccess`). The desk prints it offline.
 */
export async function keepPrintCopy(source: PrintSource, sale: SignedSale, signed: SignedFacts): Promise<DeskTicketRecord> {
  const { db } = source;
  const { open, customer, check } = sale;
  const data = await loadPriceData(db, source.userId, open.productId);
  const copy: DeskTicketRecord = {
    id: signed.ticketId, commandId: signed.commandId, number: signed.number, plate: open.plate, direction: open.direction,
    ...partyNames(await db.products.get(open.productId), customer, open.productId), driver: open.driver,
    first: { kg: open.firstPass.kg, at: open.firstPass.at }, second: { kg: signed.secondKg, at: signed.signedAt.toISOString() },
    netKg: check.net ?? 0, weighmaster: source.weighmaster,
    price: priceOf(data && pricing(data, { open, customer, net: check.net }, signed.signedAt)),
    flags: check.flags, signedAt: signed.signedAt.toISOString(), customerSigned: signed.customerSigned,
    ...(open.corrects ? { corrects: open.corrects } : {}),
    ...(open.orderId ? { orderId: open.orderId } : {}),
  };
  await db.deskTickets.put(copy);
  return copy;
}

/** Where a command stands: still to send, sent and kept by the server, or refused (with the code). */
export interface CommandState { status: OutboxStatus; code: string | null }

/**
 * A ticket's reversal on the desk (P3.6): where its command stands, the controller's decision once the desk pulled it
 * (null before), and whether a corrected ticket is weighed or signed for it already.
 */
export interface ReversalView extends CommandState { decision: ReversalRow | null; corrected: boolean }

/** A signed ticket, where its command stands, and its reversal when the ticket is reversed. */
export interface RecentTicket extends CommandState { ticket: DeskTicketRecord; reversal: ReversalView | null }

const stateOf = (command: { status: OutboxStatus; code: string | null } | undefined): CommandState =>
  ({ status: command?.status ?? "pending", code: command?.code ?? null });

/** The reversals a corrected ticket was started or signed for on this desk (open trucks, then print copies). */
async function correctedReversals(db: KarryOfflineDb, tickets: DeskTicketRecord[]): Promise<Set<string>> {
  const open = await db.openTrucks.toArray();
  return new Set([...open, ...tickets].flatMap((record) => (record.corrects ? [record.corrects.reversalId] : [])));
}

/** The tickets the desk signed last, newest first, each with its command's state and its reversal's. */
export async function recentTickets(db: KarryOfflineDb): Promise<RecentTicket[]> {
  const tickets = await db.deskTickets.orderBy("signedAt").reverse().limit(recentLimit).toArray();
  const ids = tickets.map((t) => t.reversal?.id ?? "");
  const [commands, reversals, decisions, corrected] = await Promise.all([
    db.outbox.bulkGet(tickets.map((t) => t.commandId)),
    db.outbox.bulkGet(tickets.map((t) => t.reversal?.commandId ?? "")),
    db.reversals.bulkGet(ids),
    correctedReversals(db, tickets),
  ]);
  return tickets.map((ticket, i) => ({
    ticket,
    ...stateOf(commands[i]),
    reversal: ticket.reversal ? { ...stateOf(reversals[i]), decision: decisions[i] ?? null, corrected: corrected.has(ids[i] ?? "") } : null,
  }));
}
