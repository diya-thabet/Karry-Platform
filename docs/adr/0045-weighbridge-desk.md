---
title: "ADR-0045: Weighbridge desk"
area: adr
tags: [adr, phase-3, p3-5, weighbridge, ux, field-app, offline, printing]
source: "Phase 3 sub-phase plan (sub-phases.md, P3.5), US-P3-WB-01 (UI), US-P3-WB-03 AC2"
status: proposed
last_updated: 2026-12-02
---

# ADR-0045: Weighbridge desk

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 3 sub-phases](../04-phases/phase-03-weighbridge-fuel-pilot/sub-phases.md)

- **Status:** Proposed (2026-11-27, P3.0)
- **Date:** 2026-11-27

## Context

The weighmaster works at a desk (PC or tablet), often with an unreliable network, issuing a ticket every minute or
two at peak. The field app already has enrollment, an offline outbox, device signatures and the in-app camera.

## Decision

### 1. Desk mode of the field app

An enrolled device with the `weighbridge` role opens the desk: keyboard-first, wide layout from 1024 px (tablet layout
below), plate search, pass 1 and pass 2 screens with the next field focused, an "open trucks" list (first pass done),
warnings before signing (blocked customer, over payload, tare deviation), weighmaster signature, outbox.

### 2. Printing

Browser printing with print CSS for A5 and 80 mm thermal; no printer driver integration in P3. Reprint from the ticket.

### 3. Weight entry

Manual in P3 with a mandatory indicator photo; automatic indicator capture is P6's edge agent (RULE-WB-08 then).

### 4. Device role (as built, P3.5 slice 1)

- **Chosen at enrollment, never changed afterwards.** The manager chooses `field` (default) or `weighbridge` when
  creating the code (`POST /identity/devices/enrollments` with `role`); the enrolled device inherits it. An unknown role
  is refused (`devices.role_invalid`) and the database checks it too (`ck_device_enrollments_role`, `ck_devices_role`).
  To change a device's use, revoke it and enrol it again: what a device has signed stays attributed to what it was.
- **Carried by the device's credential.** Device authentication puts the role in the principal (`device_role`), and
  the sync scope carries it, so the server decides which collections a desk receives (slice 2) without trusting the app.
- **Shown to the app and the portal.** The enrollment response and `GET /devices/me` return it (the app opens the desk
  from it, slice 3); the portal's tablet list shows each device's use.
- Existing devices and codes became `field` through the column default; nothing to migrate by hand.

### 5. Desk data (as built, P3.5 slice 2)

A `weighbridge` device's pull (`GET /sync/changes`) adds four collections, each from the module that owns it; a
`field` device gets none of them (the sources answer nothing for its scope).

| Collection | Owner | Rows | Scope and changes |
|---|---|---|---|
| `trucks` | Weighbridge | plate, `plateKey` (search), status (`active`, `unverified`), registered tare (kg, day), legal payload (kg) | the company's (a truck drives to any site); an archived truck is a remove |
| `customers` | Sales | code, legal name, basis (`t`, `m3-loose`), `blocked` with its reason | those who may load at the desk's site; one changed that may not (moved, or another site's) is a remove |
| `products` | Sales | code, name, sale unit, material | the active ones; an archived product is a remove |
| `prices` | Sales | price list versions: site's or a customer's, currency, start day, lines | the desk's site only; per list the version in force on the company's day and every later one (`PriceRules.DeskVersions`), whole at every pull (a coming version can be withdrawn) |

The prices reach the device whoever signs in at the desk; the desk shows them only to someone who may read them
(`sales.prices.unit-price`), as the portal does. The material's loose density (for a price in `m3-loose`) joins the
materials collection when the desk's price preview needs it (slice 5).

### 6. Desk shell (as built, P3.5 slice 3)

- **Routing:** the device record keeps the role from enrollment (`DeviceRecord.role`; absent on a device enrolled
  before P3.5, which stays a field tablet). After the PIN unlock, a `weighbridge` device opens the desk instead of the
  shift screens; auto-lock, the reference data and the outbox are the same.
- **Layout:** from 1024 px the weighing column on the left and the desk's state (update, storage, reference data,
  outbox) on the right; one column below.
- **Plate search:** the plate field has the focus; the weighmaster types any part of the plate, as read, in any case
  or spacing (`plateKey`, the server's rule); plates starting with it come first; Enter takes the first truck. The
  chosen truck shows whether someone verified it, its registered tare and its legal payload.
- **Storage:** Dexie schema v9 adds `trucks` (by plate key), `customers`, `products` and `prices`, filled by the next
  pull. The "last refresh" time reads the field collections only, so a field tablet, which never gets the desk's,
  still has one.

### 7. First pass and open trucks (as built, P3.5 slice 4)

- **Starting:** Enter in the plate field starts the first pass of the first truck found (the weight field has the
  focus); a truck chosen with the mouse shows its card and a "first pass" button.
- **The form:** direction (`outbound`, a sale, by default; `inbound`, a supply), the customer (optional: a walk-in sale;
  a blocked one is marked, the override comes at the second pass), the product (required), the weight, the driver
  (optional) and the indicator photo through the app's camera (RULE-WB-05: a typed weight needs it). Enter in the
  weight field keeps the pass.
- **The weight:** whole kilograms as the indicator shows them, spaces between groups allowed, more than 0 and at most
  100 000 kg; a comma or a point is refused, since "14,250" could be 14 250 kg or 14.25 kg (`weighedKg`).
- **Open trucks:** the first pass is kept in Dexie (`openTrucks`, schema v10) with the ticket's ID (UUIDv7), the
  weighmaster and the photo; one truck is never open twice (checked in the write's transaction). The desk lists the
  open trucks, oldest first, beside the weighing; a chosen open truck shows its first pass and waits for the second
  (slice 5).

### 8. Second-pass rules shared with the server (as built, P3.5 slice 5a)

`tests/vectors/scale-ticket-rules.json` holds the cases: direction, both passes (manual or the registered tare), the
company's stored-tare setting, a blocked customer and an override, with the expected net, refusal and flags. The
server's `TicketRuleVectorsTests` and the desk's `passTwoRules.test.ts` read the same file, so the desk refuses exactly
what the server refuses (weights, a negative net, the stored tare where not allowed or in the wrong place, a blocked
customer without an override) and shows the flags the ticket will carry.

The desk adds warnings that never stop a ticket: `over_payload` (net above the truck's legal payload) and
`tare_deviation` (the empty weighing more than 3 % from the registered tare, RULE-WB-01's default until the company
setting of P3.7; 3 % exactly is not warned). Refused weights get their refusal, not warnings.

### 9. Second pass at the desk (as built, P3.5 slice 5b)

Choosing an open truck (from the list or by its plate) opens its second pass: the first pass recalled (weight, time,
direction), the weight field focused, the indicator photo, and, as the weight is typed, the net with the refusal the
server would give, the desk's warnings and the flags. Both passes are typed (`manual`): the registered tare is not
offered at the desk until it knows the company's setting (`storedTareAllowed`, slice 6 with the numbering block). A
blocked customer shows why it is blocked and a site manager's override (who, and a reason of 200 characters at most);
without both the server's refusal stays. `passTwoResult` says when the ticket may be signed: a weight, its photo and no
refusal. The price preview waits for slice 5c: the desk must first know whether the person at it may see prices.

### 10. Price preview and who may see it (as built, P3.5 slice 5c)

A unit price is the sensitive field `sales.prices.unit-price`: the server shows it per role and site, and the desk must
not show more. A desk device pulls `fieldAccess` (Identity): per field user who may unlock it, the sensitive fields
their roles read on its site (custom roles and the company's field levels included). It is sent whole at every pull,
because a role's field level may change without the user changing, and a level withdrawn must not linger on the desk.

The person unlocked at the desk sees the preview only when their row reads the unit price. The desk resolves the price
from its `prices` as `PriceRules.Resolve` does (the customer's latest version in force, else the site's; the day on the
site's clock) and the amount as `TicketRules.Amounts` does for a load sold per tonne (unit price × net tonnes, rounded
half away from zero to the currency's minor units, in integers). `tests/vectors/price-preview.json` is read by Sales
`PriceVectorsTests`, Weighbridge `PriceAmountVectorsTests` and the desk's `priceRules.test.ts`. A customer invoiced in
loose m³ sees the unit price only: the volume needs the density version at issue. The server prices the ticket at
issue; the preview never travels with it.

### 11. Ticket numbers at the desk (as built, P3.5 slice 6a)

After each sync, a desk asks `GET /weighbridge/numbering/desk` for the company's policy, the stored-tare setting and
its open blocks, and keeps them in a desk-only Dexie record (`numbering`, v12). When fewer than 10 numbers are left it
reserves a block first (`POST /weighbridge/number-blocks`, with an idempotency key). A block keeps the later of the
server's next number and the desk's own, so numbers given offline and not yet uploaded stay given; a block the server no
longer lists is dropped. The next number is the oldest block's next; with none left, a provisional
`P-{desk}-{sequence}` where the company allows it (`provisional_allowed`), else the desk may not sign. The server takes a
block's numbers in order and once, so the desk takes a number only in the IndexedDB transaction that keeps its ticket
(`takeNumber`, checked again inside it), never before.

### 12. Signing the ticket (as built, P3.5 slice 6b)

Once the second pass is ready (a weight, its photo, no refusal), the weighmaster signs. The desk builds the record
member for member as the server's strict `TicketRecord` reads it (optional members left out when null; the
`tests/vectors/scale-ticket-record.json` records are built by the desk's tests and read by the server's), signs an
envelope v1 naming both indicator photos (each once) for the weighmaster, and enqueues
`weighbridge.ticket.issue.v1` with the photos as evidence, their capture records and the clock offset. The number is
taken, the command written and the open truck closed in one IndexedDB transaction (`enqueueWith` in
`@karry/offline`: a write that refuses aborts the transaction, so nothing it did stays): a number is never given
without its ticket, and a truck's ticket is never signed twice. With no number left under `online_only`, the desk
says so and keeps the truck open. The desk confirms the number (or the provisional one) and empties the weighing.

### 13. Printing and reprinting (as built, P3.5 slice 7a)

When a ticket is signed, the desk keeps its print copy (Dexie v13 `deskTickets`): what the printed ticket shows, frozen
at signing (number or provisional number, plate, direction, product and customer by code and name, driver, both
weighings, net, flags, the weighmaster by name and employee ID). The price and the amount are on the copy only when the
weighmaster who signed reads unit prices (§10), so a reprint never shows a price to someone who could not see it. The
ticket is an HTML sheet printed with the browser's dialog, offline: hidden on screen, the print CSS shows only it, on A5
or an 80 mm roll (the page size is set for that print only, as `@page` cannot change by a class). The desk lists the 20
tickets it signed last with where each command stands (to send, sent, kept by the server, refused with its code) and
their print buttons, so a reprint needs no network. The QR to verify a ticket is on the server's PDF only: the desk's
sheet says so.

Slice 7b (open): the server's PDF (`GET /documents/scale-tickets/{id}`) needs the user permission
`documents.scale-tickets.read`, and a desk authenticates as a device. A reprint of the verifiable PDF from the desk
needs a device-authorized route (the device's own site, its own tickets) or the weighmaster's user token at the desk;
that is a server decision, taken before slice 9.

### 14. The customer's or driver's signature (as built, P3.5 slice 8)

US-P3-WB-03 AC2: the customer or the driver may sign at the desk; nothing requires it. They sign **before** the
weighmaster, on the same pad as a field signature (`SignaturePad`, its minimums), because the signature's hash is a
member of the record the weighmaster signs (`customerSignature`, `sha256:` of the PNG; left out when nobody signed). The
PNG goes with the ticket's command as evidence, and the envelope names it beside both indicator photos, so the signed
record binds it. The strokes are not kept: a picture of the signature is what the ticket needs, and less is kept about a
person who is not a user. The signature can be removed and given again until the weighmaster signs.

The server's strict `TicketRecord` reader learns the optional member (a malformed hash is `weighbridge.ticket_invalid`),
the ticket keeps it (`scale_tickets.customer_signature`, nullable, so earlier tickets still read), and the ticket's API
response gives it. The desk's print copy says when the customer or driver signed.

### 15. The desk's own timing (as built, P3.5 slice 10)

TC-P3-WB-020 asks for the time per truck measured by the app. The desk keeps a clock of the weighmaster's work:
it starts at the first thing done for a truck (a key in the plate field, an open truck chosen) and stops when the
pass is kept, signed or cancelled. The first pass's time is kept with the open truck (`firstPassMs`); at signing, the
truck's time (both passes, without the loading between them) and whether the desk was online go on the ticket's print
copy (`deskTime`). The signed record is not changed and nothing is sent to the server: the time measures the desk's
screens, it is not a fact of the ticket, and a weighmaster's speed is not something the company should get from the
desk without a decision of its own. The list of the tickets signed there shows each ticket's time, the median over the
20 last against the 90 s target, and the medians online and offline apart. The session itself follows the
[usability protocol](../04-phases/phase-03-weighbridge-fuel-pilot/p3.5-usability-protocol.md).

## Consequences

- One offline, signing and enrollment stack for every field role.
- Desk timing is a budget (≤ 90 s per truck, usability session in P3.5).

## Alternatives considered

| Option | Why not |
|---|---|
| A separate desktop application | Duplicates enrollment, outbox and signatures |
| Portal page (online only) | Fails the offline requirement (AC6) |
