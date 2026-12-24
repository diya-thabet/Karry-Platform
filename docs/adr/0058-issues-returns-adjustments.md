---
title: "ADR-0058: Issues, returns and adjustments of stock"
area: adr
tags: [adr, phase-5, p5-3, inventory, stock, issue, return, adjustment, maintenance]
source: "US-P5-INV-05, 06, 07; ADR-0057"
status: proposed
last_updated: 2026-12-19
---

# ADR-0058: Issues, returns and adjustments of stock

> [Docs index](../README.md) › [ADRs](README.md) · [ADR-0057](0057-stock-ledger.md) · [P5.3 plan](../04-phases/phase-05-inventory-warehouses/p5.3-plan.md)

- **Status:** Proposed (2026-12-19, P5.3)

## Context

Stock now comes in (ADR-0057). P5.3 is where it leaves: parts to a work order or a machine, unused parts coming back,
worn parts going to quarantine, and corrections. This is the first time Inventory and Maintenance touch, and the first
time stock can go wrong by going below zero or by leaving value on an empty shelf.

## Decision

1. **An issue costs what the stock is worth, and the last unit clears the value.** The value out of a balance is
   `value × quantity ÷ balance quantity`, rounded to four decimals; when the quantity reaches zero the entry takes
   exactly the value that is left. So three issues of one unit out of three never leave value on zero stock, and the
   average (value ÷ quantity) is never a division by zero.
2. **Stock never goes below zero, at any level**: the balance, each lot, each bin placement, placement per lot, each
   serial. All are checked under the company posting lock (ADR-0057 §8), so two issues of the last unit at once let
   one through and refuse the other (`inventory.stock_short`, `inventory.stock_short_in_bin`).
3. **An issue goes to a work order, or to a machine with a reason.** A work order is preferred. It must be of the
   company and between approved and verified. A machine must be in service. Which store may serve which work order
   is not restricted (any open work order of the company, whatever its site): carried as C-52.
4. **Inventory never writes Maintenance's tables.** The issue posts its entries in Inventory's transaction and raises an
   event. Maintenance reads the work order through `IWorkOrderDirectory` (a Maintenance contract) when an issue is
   made, and takes the cost and the installed serial from the event (P5.3 slice 2): `Karry.Modules.Inventory.Contracts`
   carries `IStockIssueSubscriber`, Inventory hands each issue to it from its outbox dispatcher (as Assets does for meter
   events), and Maintenance keeps one `part_issues` row for each issue (its id is the issue's, so a redelivery changes
   nothing). The work order shows `issuedPartsCost` apart from the costs entered by hand; an issue in another currency
   than the first is kept but not added (C-53). The same bin rule as for receiving
   applies: a store with bins takes from a bin, one without takes none.
5. **Lots and serials** are named by the person issuing (no automatic first-in-first-out: which lot is a decision of
   the storekeeper, who sees the labels). A lot line names the lot, which must hold the quantity
   (`inventory.stock_short_in_lot`); a serial line names each piece once in the whole issue, tidy, without a pack, and
   each must be in this store and in the bin named (`inventory.issue_serial_missing`); a wrong shape is `inventory.issue_batch_invalid`. A serial line posts
   one ledger entry for each piece (value split equally, the last takes the rest) and the piece leaves the serial list;
   the Contracts summary carries the serials (P5.3 slice 3).
6. **Serial numbers are compared in one tidy form, stored data is not rewritten** (C-47). Installation records may be
   signed and signed records do not change, so Maintenance's serials are not upper-cased in a migration: both
   modules compare through the same function.
7. **Returns.** Unused parts (slice 4a) come back against the issue they left on, by line, to the store they left:
   - at what they cost then, never at today's average: the share of the value still out on that line, the last of it
     bringing back all that is left, so that returns add up exactly to the issue;
   - never more than is still out on the line (`inventory.return_too_much`), read under the posting lock. The cap is per
     issue line, which is stricter than per work order and item, and also covers issues straight to a machine;
   - a piece is named and comes back once; a store with bins says in which bin;
   - whatever became of the work order since: leftovers often come back after the job is verified;
   - by whoever may issue from the store (`inventory.stock.issue`; there is no permission of its own).
   Maintenance is told through the same `IStockIssueSubscriber`, under the return's own id and below zero, so the cost of
   the work order goes down by it. Another store than the one of the issue is a transfer (P5.5).
   **Worn parts** (slice 4b) are not a return: what comes off the machine is the old part, not the one issued. It has
   another serial number, it does not lower what is still out on an issue, and Maintenance is not told. So they are a
   document of their own (`worn_parts`, append-only):
   - of a work order or a machine of the company, whatever its state: worn parts come in late;
   - at value 0, each line to `refurbish` or to `scrap`, its lot or serial numbers given as for goods received;
   - into a store of the kind `quarantine` only (`inventory.worn_parts_need_quarantine`), by whoever may issue there.
   A person adds a quarantine store like another (this changes ADR-0056 §3, where the system made it). It takes nothing
   else: receipts, opening balances and issues are refused (`inventory.store_is_quarantine`). It does not count against
   the one store of a site, so a store never changes to or from this kind (`inventory.quarantine_kind_fixed`): that
   would go round the limit, and put parts worth nothing on the shelf. Scrapped parts leave
   it by an adjustment (§8); a refurbished one cannot go back to use yet (C-55).
8. **Adjustments** (slice 5) follow the opening-balance pattern: submitted with a reason and signed lines (plus and
   minus), approved by a different person who holds `inventory.stock.approve-adjustment`.
   - Submitting tries the lines and forgets the result: nothing moves and no entry is written before the approval.
   - What is approved is exactly what is posted. On approval every line is counted again, and when one would come out
     differently (another value, a lot or piece gone, too little left) the whole is refused
     (`inventory.adjustment_changed`). Other movements of the item that leave the line the same do not matter.
   - What is missing leaves at the store's average, as an issue does. What is found is worth the average the store had,
     so it does not change it; for an item the store holds none of, the person gives a unit cost, and only then
     (`inventory.adjustment_cost_invalid`): found stock never comes in at nothing by accident.
   - What is found is posted before what is missing, so stock put right between two bins keeps its value. One serial
     number cannot be found and missing in the same adjustment: moving a piece between bins waits for C-50.
   - Stock of an archived item can be written off, not added. A quarantine store has minus lines only: that is how
     scrapped parts leave it, and what is put in goes through the worn parts, which have a condition.
9. **Permissions** are lowercase with hyphens: `inventory.stock.issue` and `inventory.stock.adjust` (tenant
   administrator, site manager, storekeeper), `inventory.stock.approve-adjustment` (tenant administrator, finance).
10. **The nightly check covers this too** (slice 6, extends ADR-0057 §14):
    - the quantity of a lot placed in bins is never more than the store holds of that lot (`placed-lot`);
    - a balance of nothing is worth nothing (`empty-value`);
    - no more came back of an issue line than left on it, nor for more, and a line that came back whole came back at
      its whole value (`returned`, `returned-value`);
    - Maintenance keeps the same amount for every issue and return (`cost`), asked through its contract
      `IIssuedPartCosts`. What was posted in the last hour is left out, as it may still be on its way, and so is what is
      older than 35 days: a missing cost is reported every night for a month, not for ever.
    It only reports, as before (C-51).
11. **The pieces issued to a work order are offered when a part is replaced** (slice 7c). Maintenance asks Inventory
    through `IIssuedPieces` and keeps no copy: what was issued before counts too, and nothing lags behind an event.
    - Offered are the serial numbers issued to the work order, less those that came back of the same issue, less those
      already on the machine.
    - They are offered, not required. A part can come from elsewhere than a store, and a refusal would stop the
      verification of work that is done: another number is accepted, and the person is told it was not issued.
    - Two spellings of a number are the same without the blanks around it and in capitals. Fitted parts keep the number
      as it was typed: history is not rewritten.
    - An item of the stock is not linked to a part of the catalogue, so the item code is shown and the person chooses.
12. **What issued parts cost is shown in each currency** (slice 7c) and never added together. The answer keeps the first
    amount in its old fields too.

## Consequences

- Costs reach the work order only through an event, so a failed delivery leaves an issue without its cost on the work
  order until it is delivered again: the handler is idempotent and the nightly check compares the two (§10).
- The device signature of the receiver and the offline issue (INV-05 AC1, AC4) wait for the store tablet (P5.4, C-44).
