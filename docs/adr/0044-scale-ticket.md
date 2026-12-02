---
title: "ADR-0044: Scale ticket"
area: adr
tags: [adr, phase-3, p3-4, weighbridge, ticket, signatures, units, immutability]
source: "Phase 3 sub-phase plan (sub-phases.md, P3.4), US-P3-WB-01 AC1–AC5, US-P3-WB-04"
status: proposed
last_updated: 2026-12-02
---

# ADR-0044: Scale ticket

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 3 sub-phases](../04-phases/phase-03-weighbridge-fuel-pilot/sub-phases.md)

- **Status:** Proposed (2026-11-27, P3.0)
- **Date:** 2026-11-27

## Context

A ticket is the money leaving the quarry: two weighings, the net, a frozen price, a signature, a PDF. Mass is the
authoritative measure; volumes are derived from it (spec review M2).

## Decision

### 1. One ticket, two signed passes

`first_pass` and `second_pass` (weight in kg, time, source `MANUAL` in P3, indicator photo hash), direction inbound or
outbound, truck, driver, customer, product, optional order. Net in kg = second − first (outbound) or first − second
(inbound); never negative on a ticket (reversals carry the sign). Tonnes and, for `m3 LOOSE` customers, volume are
derived through the units engine with the **density version id** in force at the second pass, stored on the ticket.

### 2. Rules at issue

Blocked customer → refused unless the site manager's override (RULE-WB-07, audited). Stored-tare single pass only when
the tenant allows it, flagged `STORED_TARE`. A manual weight needs an in-app indicator photo (RULE-WB-05).

As built (P3.4): the company's setting sits beside its numbering policy (off by default).
`PUT /api/v1/weighbridge/numbering/stored-tare` changes it with `weighbridge.numbering.manage`, a recent sign-in and
`If-Match`, and is ledgered as `weighbridge.stored_tare_policy_changed.v1`. `GET /numbering` and the desk's
`GET /numbering/desk` return it as `storedTareAllowed`, so a desk offers a single pass only where it is allowed. The
server still checks it at issue.

### 3. Immutable

The weighmaster's signature envelope covers weights, photo hashes, parties, product and price. The table is
append-only (trigger, revoked `UPDATE`/`DELETE`); corrections only by reversal (ADR-0042's sibling flow, P3.6).

### 4. The desk's command (as built in P3.4)

A desk sends a ticket as the sync command `weighbridge.ticket.issue.v1`: `{record, envelope, deviceSignature}`, read
strictly like FieldOps' signed records (Trust's `SignedPayloads`, ADR-0034 §5). The record (type
`weighbridge.scale_ticket`, version 1) is the ticket ID the desk gives, its number (`number`, or `provisionalNumber`
offline), `direction`, `truckId`, `driver`, `customerId`, `productId`, `firstPass` and `secondPass` (`kg`, `at`,
`source` `manual` or `stored_tare`, `photo` as `sha256:…`) and an `override` (`by`, `reason`). The price is not in the
record: the server freezes the price list's at the second pass (ADR-0042); the desk's preview is only a preview.

- The weighmaster is the envelope's signer; the ticket keeps its envelope and command IDs.
- The same signed record sent again stores nothing new (accepted, same ticket); another record with the same ticket
  ID is refused.
- Unlike a field fact (ADR-0031 §3), a ticket breaking a rule at issue is refused for good: a blocked customer without
  an override, a number the desk does not hold or out of order, a missing price, an unknown truck, customer or product.
  A stored tare or an override is stored and flagged (outcome `conflict`).
- A provisional ticket gets the site's next number in the transaction that stores it (ADR-0043 §2): commands come in
  the desk's order, so its provisional tickets are numbered in it. A stored ticket therefore never changes: `UPDATE`
  is refused by the trigger and revoked, like `DELETE` and `TRUNCATE`.

### 5. The ticket's PDF (as built in P3.4)

Documents prints a ticket (ADR-0040 as built, P3.4): `GET /api/v1/documents/scale-tickets/{ticketId}` on A5 or an 80 mm
roll, the reader's lines (the price masked for a role that may not read prices), the content hash and a QR to the
public page, which names the ticket by its number (its provisional number beside it when it had one). Each print is a
new envelope; the ticket itself never changes.

### 6. Tickets in review (as built in P3.4)

Each issued ticket is put up for review (Verification, ADR-0037) in the transaction that issues it, as record type
`weighbridge.scale_ticket`, version 1: its hash is the signed record's (`payloadHash`), its producer the weighmaster,
it covers the two passes and carries the ticket's flags; it names no machine. A company may publish a review policy for
tickets (auto-approval, SLA). A ticket is never corrected in place: a correction is refused
(`weighbridge.ticket_not_correctable`), so the controller rejects it with a reason and the site reverses it (P3.6).
The weighmaster may not decide on their own tickets.

## Consequences

- A ticket can be verified by anyone from its QR (ADR-0040's public page).
- Weighbridge records join Verification (`IReviewableRecord`) and Integrity (rules) without new engines.

## Alternatives considered

| Option | Why not |
|---|---|
| Store tonnes only | Loses the scale's resolution and the audit trail back to the indicator reading |
| Editable until printed | Printing is not a control point; the signature is |
