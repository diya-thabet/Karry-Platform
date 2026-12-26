---
title: "ADR-0057: The stock ledger and weighted average cost"
area: adr
tags: [adr, phase-5, p5-2, inventory, stock, ledger, costing]
source: "US-P5-INV-03, 04, 08; computational engines §10.9"
status: proposed
last_updated: 2026-12-17
---

# ADR-0057: The stock ledger and weighted average cost

> [Docs index](../README.md) › [ADRs](README.md) · [ADR-0056](0056-inventory.md) · [P5.2 plan](../04-phases/phase-05-inventory-warehouses/p5.2-plan.md)

- **Status:** Proposed (2026-12-17, P5.2)

## Context

Stock on hand must equal the sum of what moved (INV-08), and every movement carries a cost, so that issues, variances
and transfers can be valued. Sites may use a currency other than the company's.

## Decision

1. **Every movement is an entry** in `inventory.stock_entries`: store, item, quantity (positive in, negative out),
   base unit, value, currency, and the document that caused it. Entries are append-only: the database refuses to change
   or delete one. A mistake is corrected by another movement.
2. **A balance per item and store** holds quantity and value. It is changed in the same transaction as the entries, and
   is what the entries add up to, exactly, for both.
3. **Value is the number that is kept; average cost is value ÷ quantity**, shown to four decimals. Nothing is
   recomputed from a rounded average, so no cent drifts. A movement out takes value in proportion to quantity, and the
   one that empties a balance takes all the value left.
4. **The average is per item and per store**, never company-wide: two stores may be in different currencies. A store's
   currency is its site's, else the company's. A balance keeps the currency it started with; a receipt in another one
   is refused. A transfer (P5.5) moves quantity and value out at the sender's average, into the receiver's.
5. **A balance never goes below zero.** The database holds this. An offline issue that finds too little (P5.4) is
   kept as an exception for a person to settle, and is not posted as a negative entry.
6. **Quantities** are in the item's base unit, to three decimals. A receipt line may be given in one of the item's
   packs; the pack's factor turns it into base units, and the value is the number of packs times the price of one.
7. **An item's unit, tracking and packs are fixed once it has had stock.** The item records when; changing the unit or
   the tracking, and changing the size of a pack or taking one away, are then refused, from the screen and from the Excel
   import. New packs can be added. Papers and signed records speak of "two cartons": they have to mean the same later. A
   delivery signed on a store tablet counts as having had stock from the moment it is recorded, before it is priced.
   What is left open: a delivery signed offline for an item that never had stock is worth what the pack is when the
   tablet's record arrives, if someone changed the pack in between.
8. **Posting is one at a time per company** (a transaction lock), so two receipts cannot both start from the same balance,
   receipt numbers (`GR-2026-0001`) stay apart and postings cannot deadlock.
9. **Portal movements are recorded with the person's account** and their ledger entry. The signature of a person on a
   device comes with the store tablet (P5.4, C-44), as for the other signed records.
10. **Costs are a sensitive field** (`inventory.stock.cost`): administrators, finance, site managers and storekeepers
    write them, executives and planners read them, anyone else sees none. The price typed on a receipt is not checked
    against the field: the permission to receive into that store covers it.

11. **Lots and serial numbers break down the quantity only** (P5.2 slice 2). Value and the average stay on the balance of
    the item in the store. A lot is kept per store; a serial number is in stock once per item in the whole company, and
    one ledger entry is written for each. Both are trimmed and kept in capitals. A serial line has a whole number of
    pieces, one number each, and no pack.
12. **An opening balance is approved before it counts** (US-P5-INV-03, P5.2 slice 3). A storekeeper submits what a store
    held, line by line as for goods received; nothing moves. A second person with `inventory.stock.approve-opening`
    (tenant administrator, finance) approves it, and only then it posts: one receipt, entries of kind `opening`. The
    person who submitted never approves, whatever their role. Approval checks everything again (items, currency, serial
    numbers) and refuses an item that already has stock in the store: a later correction is an adjustment (P5.3). A
    store has one opening balance waiting at a time.
13. **A bin is only a place** (US-P5-INV-01 AC3, P5.2 slice 4). Value and average cost stay on the balance of the item in
    the store; a bin says where some of the quantity is. A store with active bins needs a bin on every line it receives;
    a store without takes none; the bin is one of that store. Placements (`stock_placements`, per item, bin and lot) are
    kept beside the balance; stock that arrived before the store had bins has no placement, which means "not placed".
    A bin code is trimmed, in capitals and unique in its store; a bin that holds stock or a serial number is not
    archived. Moving stock between bins, and placing stock that arrived unplaced, come with the movements (P5.3, P5.5).
14. **A nightly check compares the stock with its ledger** (P5.2 slice 5). In the Workers, company by company, in
    `stock-ledger-check`: a balance's quantity and value against the sum of its entries; a lot against the entries of
    that lot; the serial numbers in stock against the entries that carry one; the quantity placed in bins against the
    balance (placed is never more than held; unplaced stock is allowed). A difference is logged as an error and never
    repaired by the check: a person looks into it.

## Consequences

The balance is a cache of the entries; a job compares the two and reports a difference (INV-08 AC2). Correcting a
wrong receipt needs the adjustment of P5.3. A company that wants one average over all its stores has to compute it in a
report.
