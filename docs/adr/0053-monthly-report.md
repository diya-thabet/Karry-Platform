---
title: "ADR-0053: The monthly savings and integrity report"
area: adr
tags: [adr, phase-3, p3-13, report, savings, fuel, documents]
source: "US-P3-INT-02; Phase 3 sub-phase plan (sub-phases.md, P3.13)"
status: proposed
last_updated: 2026-12-10
---

# ADR-0053: The monthly savings and integrity report

> [Docs index](../README.md) › [ADRs](README.md) · [P3.13 slice plan](../04-phases/phase-03-weighbridge-fuel-pilot/p3.13-plan.md)

- **Status:** Proposed (2026-12-10, P3.13)
- **Date:** 2026-12-10

## Context

Executives get one document a month: what was found, what was fixed, and an estimate of the fuel it saved. An estimate
nobody can check is worse than none, and no record holds a fuel price.

## Decision

### 1. When and for what

One report per company and calendar month, made on the 1st of the next month on the company's clock (its time zone),
or at the first run after it if the job was down. A month runs from midnight to midnight on that clock, and a record counts in it by the time the server took it: a late
upload falls in the next month, so the figures of a month never change.

### 2. Fuel saved

A machine's **baseline** is its first three months with measured use, all before the reported month, with at least 8
intervals between them. It does not move afterwards, so a lasting improvement stays visible.

```
rate          = litres ÷ use                       (measured intervals only; hours and km apart)
saved litres  = baseline rate × month's use − month's litres
```

A negative figure means the machine burnt more. A machine without a baseline is counted and not compared. Estimates
(a failed meter) are left out. The worked example is in `FuelSavingsTests`.

### 3. Value

The company sets its fuel price per litre for a month, with its currency (`fuel.prices.manage`: administrator or finance,
with a second factor; a correction is a new entry); the report uses the latest price set for
that month or an earlier one and names it. Only a price set before the month ended
counts, so enter it during the month. With no price, the report gives litres and no value. A machine measured in hours
and in kilometres is two comparisons.

### 4. The document

Its content hash is computed from the figures alone (sorted, invariant, no time of making). It is issued once per
company and month: asking again returns the same envelope. The PDF is kept with it (`documents.monthly_reports`), as
the QR's token is never stored; the envelope has no site. It is printed in French or English by the company's
language (Arabic and N'Ko fall back to French, like the other documents). The public verification page shows that the document is
genuine, whose it is and for which month, not its figures. The e-mail carries a link to the portal, not the file.

### 5. Where it lives

Documents makes it; every figure comes through the owning module's contracts.

### 6. What each figure counts

| Figure | Definition |
|---|---|
| Flags opened; flags resolved by a case; flags cleared | By opening and closing time. A flag closed through a case is a person's decision; one cleared closed when judged again |
| Cases resolved | By resolution time |
| Ticket corrections | Reversals that took effect (a signed ticket is corrected no other way, ADR-0051) |
| Signed records | Distinct records signed, however many signatures or versions (paper forms replaced) |
| Entries decided; hours to decide | From reaching the review queue to the first approval, rejection or correction; median and 90th percentile by nearest rank. Policy approvals are not counted |
| Entries waiting | In the queue at the month's end with no decision |

## Consequences

- No value is claimed in a company's first three months of refuels, or without a price.
- A saving is a difference of rates, not proof of its cause: the report says so.

## Alternatives considered

| Option | Why not |
|---|---|
| The three months before each report as the baseline | A saving would vanish once it became the habit |
| A price on each delivery | Changes the signed delivery record and the tablet; many sites do not see the invoice |
| Comparing the company's total litres | More work burns more fuel: only a rate compares |
