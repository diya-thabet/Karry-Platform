---
title: "ADR-0051: Ticket Reversals, Delivery Notes, Sales Orders and the Daily Close"
area: adr
tags: [adr, phase-3, p3-6, weighbridge, sales, reversal, four-eyes, delivery-note, orders, daily-close]
source: "Phase 3 sub-phase plan (sub-phases.md, P3.6), US-P3-WB-02, US-P3-WB-03 AC1, US-P3-WB-05, US-P3-SAL-03; ADR-0044 §3 and §6"
status: proposed
last_updated: 2026-12-03
---

# ADR-0051: Ticket reversals, delivery notes, sales orders and the daily close

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 3 sub-phases](../04-phases/phase-03-weighbridge-fuel-pilot/sub-phases.md#p36--reversals-delivery-notes-orders--daily-close) · [P3.6 slice plan](../04-phases/phase-03-weighbridge-fuel-pilot/p3.6-plan.md)

- **Status:** Proposed (2026-12-03, P3.6 planning)
- **Date:** 2026-12-03
- **Related:** [ADR-0043](0043-gap-free-ticket-numbering.md) (numbering), [ADR-0044](0044-scale-ticket.md) (the ticket,
  immutable, §3 and §6), [ADR-0045](0045-weighbridge-desk.md) (the desk), [ADR-0040](0040-documents-and-public-verification.md)
  (PDFs and public verification), [ADR-0037](0037-verification-engine.md) (review and separation of duties)

## Context

A signed ticket never changes (ADR-0044 §3). A wrong one must still be fixed, and the fix must be auditable:
who asked, who agreed, and why. The driver also needs a paper to take away. The commercial side needs orders to
deliver against, and the site needs to close its day so that nobody adds tickets to a day already reported.

P3.6 builds these four things on the ticket of P3.4 and the desk of P3.5.

## Decision

### 1. A reversal is its own signed record, asked for at the desk

- **Who asks:** the weighmaster, at the desk, from the list of the tickets the desk signed (ADR-0045 §13). The desk works
  offline, so the request works offline too.
- **How it is signed:** like a ticket. The record `weighbridge.ticket_reversal` (version 1) names the original ticket
  and gives the reason (1 to 500 characters). The weighmaster signs its envelope. The desk sends it as the sync command
  `weighbridge.ticket.reverse.v1`.
- **What the server checks when it stores the request:**
  - the original exists, on the desk's own site;
  - the original is not already reversed or awaiting a reversal.

  A refused request is refused for good, as a ticket is.
- **Pending first:** a reversal is **pending** when it is stored. A pending reversal changes nothing: the original still
  counts in every total, export and order (TC-P3-WB-005).

### 2. The controller's countersignature makes it effective

- **Who decides:** a person with `weighbridge.reversals.countersign` (Controller and Tenant Admin by default), in the
  portal, after a recent sign-in.
- **The decision:**
  - **countersign:** the reversal becomes effective;
  - **decline:** with a reason; the original stands and may be reversed again later.
- **Four-eyes:** the countersigner is never the weighmaster who signed the reversal (TC-P3-WB-021), nor the original
  ticket's weighmaster. The rule is checked on the server and proved by a mutation check (allowing the same person must
  fail a test).
- **What the decision records:** the reversal record's hash, the decision, the person and the time, in the reversal's
  ledger entry. The countersignature is this ledgered decision bound to the signed request. It is not a second device
  signature: the controller works in the portal, not on a desk.

### 3. What an effective reversal changes, and what it does not

- **The original is never changed.** It shows "Reversed by …" through the reversal, read beside it.
- **The quantities:** the reversal counts as the original's net and amount negated, with the original's product,
  customer, site and order. Totals, exports, the daily close and order progress add the two, so the pair weighs zero.
- **No ticket number:** a reversal takes no number from the site's ticket sequence. That sequence counts the sale
  tickets the desks issue (ADR-0043), and a reversal is not a sale. It is shown as "Reversal of No. N".
- **A corrected ticket:** the desk may issue one afterwards. It is an ordinary new ticket with its own number, and
  its record has an optional member `corrects` naming the original and the reversal (US-P3-WB-02 AC2). The server
  accepts `corrects` only when that reversal of that original is effective.
  *As built (P3.6 slice 5):* the effective reversal must also be of the desk's site, and a reversal is corrected by
  one ticket at most (refused `weighbridge.correction_exists`; a unique index backs it). The desk learns the decision
  from the `reversals` sync collection (the site's reversals of the last 30 days, whole at every pull) and offers the
  corrected ticket from the reversed row as a new weighing of the same truck, with its own passes and photos. Reusing
  the original's weights without weighing again would make the original's photos evidence of the new envelope; it is
  not built. A declined reversal leaves the ticket reversible again at the desk.
- **The reversal rate:** the count of reversals per weighmaster is a read model for RULE-WB-06 and the dashboard
  (P3.7, US-P3-WB-02 AC3).

### 4. The delivery note is a print of the ticket for the customer

The delivery note is a Documents renderer (ADR-0040), not a new record:

- **What it shows:** the ticket's customer, product, quantity in the sale unit, truck, driver, the signatures (the
  weighmaster's, and the customer's or driver's when given, ADR-0045 §14) and the QR of the ticket's public page.
- **Variants:**
  - per ticket: `GET /documents/delivery-notes/{ticketId}`;
  - per order and day: one page listing that order's tickets of the day.
- **Prices:** the note never carries a price. It is the paper that goes with the truck.
- **Reversals:** the note of a reversed ticket says so.

*As built (P3.6 slice 6a):* each print of a note is its own signed document, envelope type `delivery_note`, ledgered as
`documents.scale_ticket_issued.v1` with `document = delivery_note`; its QR verifies the note on the public page. The
note says whether the customer signed and whether the ticket is reversed (Weighbridge's `TicketFacts`). Coded values
(direction, pass source) are translated by the renderer. The desk does not print it yet: that needs a server PDF route
a desk may call, an owner decision shared with slice 7b.

*As built (P3.6 slice 10a, the note of an order's day):* `GET /documents/delivery-notes/orders/{orderId}?day` issues a
signed, ledgered `order_delivery_note` envelope, under the ticket-print permission and the order's site scope. The day
is the site's own. It lists each load (number, time, truck, quantity, whether the customer signed), says when a load is
reversed or its reversal awaits the controller, and totals every load but those with an effective reversal. A day
without a load is refused (`documents.order_note_empty`). The portal prints it from the orders page, for open and closed
orders alike.

### 5. Sales orders are Sales', and the ticket names one

- **The order (Sales):**
  - fields: customer, site, product, ordered quantity in the product's sale unit, delivery window (from, to) and status
    (`open`, `in_progress`, `fulfilled`, `cancelled`);
  - the progress is the sum of the effective nets of its tickets, in the sale unit (reversals included, §3);
  - an over-delivery tolerance in percent: a company setting, 10 % by default.
- **The desk:**
  - it pulls the orders of its site that are open or in progress, as a sync collection like the customers;
  - the weighmaster may choose an order on the first pass;
  - the ticket record gains an optional `orderId`, so earlier records still read;
  - on the second pass, the desk warns when the ticket would take the order past its tolerance. The warning never
    blocks, as the server never refuses for it.
- **The server:**
  - it checks that the order is the ticket's customer's, at the site, for the product, and not cancelled; otherwise the
    ticket is refused;
  - it flags `ORDER_OVER_TOLERANCE` when the order goes past its tolerance (TC-P3-SAL-005).
- **Status:** an order becomes `in_progress` at its first ticket. Someone marks it `fulfilled` in the portal; the
  status never changes by itself, because a quarry often delivers a little past an order on purpose.

*As built (P3.6 slice 7a):*

- **Status:** the stored status is `open`, `fulfilled` or `cancelled`. `in_progress` is read, not stored: an open order
  with a counted ticket.
- **Unit:** an order's quantity is in the customer's invoicing basis when it is written (`t` or `m3-loose`). The order
  keeps that unit, its customer and its site; changing them means cancelling and writing a new order.
- **Progress:** Weighbridge gives it through its contract `IOrderProgress`: for each order, the count of tickets that
  still count, their tonnes and their loose m³. Sales picks the order's unit. A ticket whose reversal is effective
  counts for nothing.
- **Tolerance:** `PUT /sales/settings/order-tolerance` sets it, in percent with one decimal, 0 to 100. It is ledgered,
  and exactly at the tolerance is not past it.
- **Permissions:** `sales.orders.read` and `sales.orders.manage`, both tenant-wide.

*As built (P3.6 slice 8):*

- **The desk's collection:** `orders` holds the open orders of the desk's site, whole at every pull, because their
  progress changes with every ticket and not with the order. Each row carries what the synced tickets delivered and
  the order's limit (the quantity with the company's tolerance), so the desk never computes the tolerance itself.
- **The first pass:** the weighmaster may choose one of the chosen customer's open orders; it takes the order's
  product, and changing the customer or the product away from the order drops it.
- **The warning:** the desk adds its own tickets for the order that the server has not confirmed yet. It warns only for
  an order in tonnes, comparing in grams: the desk holds no density to turn a mass into loose m³, so an order in loose
  m³ is flagged by the server alone.
- **The server:** Sales gives the order through `ISalesDirectory.OrderAsync` (its parties, unit, limit and whether it is
  cancelled); Weighbridge refuses `weighbridge.order_unknown`, `weighbridge.order_mismatch` or
  `weighbridge.order_cancelled` before a number is consumed, and flags `ORDER_OVER_TOLERANCE`. A fulfilled order still
  takes tickets: a quarry often delivers a little past an order on purpose.
- **Offline:** an order cancelled while a desk was offline makes its ticket refused for good, as this section decided.
  The signed record stays on the desk and the outbox explains the refusal.

### 6. The daily close is signed at the desk, and later tickets of a closed day wait for a controller

- **Closing the day:** the weighmaster closes a site's day at the desk, online, since the totals are the server's:
  - the desk shows the server's totals for that day: count and tonnes per product and per customer, reversals included;
  - the weighmaster signs a `weighbridge.daily_close` record holding those totals and their hash.
  - The day follows the site's clock.
- **The record:** the close is stored with its PDF (Documents) and is immutable. A site's day is closed at most once.
- **Tickets dated in a closed day:**
  - a ticket whose second pass falls on a closed day (an offline desk syncing late) is still stored. Refusing it would
    lose a signed sale;
  - it is flagged `AFTER_CLOSE` and sent to review, where a controller must approve it (TC-P3-WB-022). Until then it is
    listed apart from the close's totals.
- **Reversals:** a reversal countersigned after the close is reported the same way, beside the close and never inside
  it.

*As built (P3.6 slice 9a, the server):*

- **Totals:** in whole kg, not tonnes, so the signed JSON reads the same on the server and the desk: the tickets that count,
  the ones taken out by an effective reversal (`reversed`), and lines per product and per customer (`id` null for
  walk-in sales), sorted by ID so the same day always hashes the same. The hash is Trust's canonical JSON hash of the
  totals.
- **Reading the day:** `GET /weighbridge/desk/day?day=` is for a desk only: the site is its device's. It answers the day's
  instants on the site's clock, the site's today, the totals and their hash, and the close once there is one.
- **The close:** the sync command `weighbridge.day.close.v1` carries the record `weighbridge.daily_close` (`closeId`, `day`,
  `totals`, `totalsHash`). It is refused when:
  - the totals do not hash to the record's hash (`weighbridge.close_invalid`);
  - the day's tickets changed since they were read (`weighbridge.close_totals_changed`: read them again and sign again);
  - the day is after the site's today (`weighbridge.close_day_future`);
  - the day is closed already (`weighbridge.day_closed`).
- **Storage:** the close is stored with the instants it covers, so a later ticket is placed by its second pass without
  the time zone. `daily_closes` refuses every update and deletion (a trigger), and the close is ledgered as
  `weighbridge.day_closed.v1`.
- **Later tickets:** a ticket whose second pass falls on a closed day is issued and flagged `AFTER_CLOSE`; the close keeps
  the totals it signed.
*As built (P3.6 slice 9b, the desk):*

- **Reading:** a **Daily close** panel reads a day only online; offline it says so and signs nothing, since a close
  is checked against the server's totals of the moment.
- **Signing:** the record carries the totals exactly as the server sent them, with their hash, so the server recomputes
  the same hash. The desk names the lines from its own data (products and customers), only for display.
- **Sending:** the command joins the outbox like any other, and the outbox sends a new command at once. The panel follows
  it: sending, then the day closed (read again from the server), or the refusal explained. The weighmaster reads the
  day again after `close_totals_changed`.
*As built (P3.6 slice 9c, the close's PDF):*

- **Document:** `GET /documents/daily-closes/{closeId}` (A5 or 80 mm, `documents.scale-tickets.read`, the reader's sites
  only) prints the signed totals in kg and tonnes, per product and per customer, the reversed tickets apart, the totals
  hash, and how many tickets of the day came after the close. No price.
- **Envelope:** each print is a `daily_close` envelope, ledgered as `documents.daily_close_issued.v1`, verifiable from
  its QR like a ticket.
- **Later tickets:** counted when the PDF is made (the day's tickets now, less those the close counted), through
  Weighbridge's `IDayCloseFacts`.
*As built (P3.6 slice 9d, the portal):*

- **Reading:** `GET /weighbridge/daily-closes?siteId&day` (`weighbridge.tickets.read`) answers the close of a site's day,
  or none; a site outside the reader's reads as not closed.
- **Shown:** the tickets page shows a closed day's signed count and tonnes, its PDF (A5 or 80 mm), the tickets that
  arrived after it (`AFTER_CLOSE`) and the reversals that took effect after it. These two lists are read from the
  day's tickets and the site's reversals, never stored in the close.

## Consequences

- No signed record is ever changed: a correction is a reversal plus a new ticket, and both are signed.
- Totals in every place (export, close, order progress) must add reversals. One function in Weighbridge gives the
  effective quantities, and every reader uses it.
- The desk gains three flows: reverse, choose an order, close the day. The ticket record gains two optional members,
  `orderId` and `corrects`, each read by the shared record vectors.
- The four-eyes rule on reversals is a security change (`Trust`). It gets a review pass and a mutation check.

## Alternatives considered

| Option | Why not |
|---|---|
| A reversal as a negative row in the ticket table, with a number from the site's sequence | The sequence would count corrections as sales; a desk would need a number for a correction it may make offline. A record of its own keeps the sale sequence clean. |
| The reversal asked for in the portal only | The weighmaster works at the desk, often offline, and is the person who saw the mistake. |
| A second device signature by the controller | Controllers work in the portal. A ledgered decision after a recent sign-in, bound to the record's hash, is what Verification already uses for decisions. |
| Refuse tickets dated in a closed day | Loses a signed sale from an offline desk; review keeps it and makes it visible. |
| An order fulfilled automatically at its quantity | Quarries deliver past orders on purpose; the person decides, the tolerance warns. |
