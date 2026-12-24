---
title: "ADR-0059: The store tablet: signed issues made offline, and those that could not be posted"
area: adr
tags: [inventory, stock, issues, offline, sync, store-tablet, signatures, exceptions, phase-5]
source: "Phase 5 sub-phase P5.4"
status: proposed
last_updated: 2026-12-24
---

# ADR-0059 — The store tablet: signed issues made offline, and those that could not be posted

> [Docs index](../README.md) › [adr](README.md)

- **Status:** Proposed (2026-12-24, P5.4)
- **Date:** 2026-12-24
- **Deciders:** Product owner, software architect
- **Related:** US-P5-INV-05 (AC1, AC4); C-42, C-44; [ADR-0031](0031-sync-command-processing.md) (sync commands),
  [ADR-0045](0045-weighbridge-desk.md) (device roles), [ADR-0052](0052-co-signed-records.md) (two signatures),
  [ADR-0056 §10](0056-inventory.md), [ADR-0057 §5](0057-stock-ledger.md), [ADR-0058](0058-issues-returns-adjustments.md),
  [P5.4 plan](../04-phases/phase-05-inventory-warehouses/p5.4-plan.md)

## Context

A storekeeper hands parts over where there may be no network. The parts have left whatever the server thinks. A signed
fact is never refused for a business reason (ADR-0031 §3), and a balance never goes below zero (ADR-0057 §5). Both hold
only if the signed issue and its posting are two things.

## Decision

1. **The signed issue is kept apart from its posting.** The command `inventory.issue.record.v1` stores an append-only
   record: the store, the work order or the machine with a reason, the lines, the time, and the envelopes of the
   storekeeper and of the receiver. Then the server tries to post it as a portal issue is posted, by the same rules.
2. **Refused for good** are only a payload of the wrong shape, an envelope bound to another record or that Trust
   refuses, a store the company does not have, and an identifier used again with other content.
3. **Posted, with flags for a person to look at:** the work order was closed meanwhile, the machine is out of
   service, a signer may not sign on the site, the receiver is the storekeeper, the store is of another site, or the
   store had named keepers on the signed day and the person who gave the parts was not one (a store that names nobody
   flags nothing).
4. **Kept as an exception, not posted** (an "unposted issue" in the code and the API), when the stock cannot say where the parts came from: too little held; a bin, lot
   or serial number that is not there; an item that cannot be used; a currency that changed; a work order
   or machine the company does not have; a store archived or for quarantine. Nothing is deducted, not
   even for the lines that could have been.
5. **An exception is settled by a person in the portal**, once: posted again when the stock has been put right, or
   closed with a reason by someone who approves adjustments and did not sign it. The signed lines are never changed; a
   corrected bin, lot or serial number is recorded beside them.
6. **One posting for one signed issue.** The posted issue carries the signed record's identifier, unique in the database:
   the same command sent twice, or an exception settled twice, posts once.
7. **Two times.** The ledger entry has the time it was posted, and the average cost is that of the posting. The signed time
   is kept on the record and shown. Nothing is dated back.
8. **Who acted is the signer**, taken from the envelope, not the account of the upload.
9. **A device role, `store`.** Such a tablet belongs to a site; the person picks one of the site's stores and the record
   names it. It gets the site's active stores that issue, their bins, the items in use, what is held (by item, with lots,
   serial numbers and bins, never a cost) and the site's work orders open for parts.
10. **The tablet warns of a shortfall and does not block it.** Its figures may be old; the part is in the person's hand.
    What it shows is what it last received, less its own issues not sent yet.
11. **Goods received on the tablet wait for their prices.** A delivery note often has none, and stock without a price
    cannot be valued: at zero, or at today's average, it would falsify the average cost, which nothing revalues.
    - `inventory.delivery.record.v1` keeps what one storekeeper signed: the store, the supplier, the paper, the lines and
      the time. A record with a price is refused. It is never posted by itself, and is flagged by the rules of §3.
    - Someone who may receive into the store gives the price of every line in the portal. It is then received as any
      other goods, by the same rules, dated the day it was signed for on the site's clock. The item, the quantity and the
      pack stay as signed; the lot, the serial numbers and the bin are the office's word, on the receipt.
    - Or someone who approves adjustments, and did not sign it, closes it with a reason.
    - One receipt for one signed delivery, unique in the database.
    - While it waits, it names the store's receipts of the same supplier and paper: the same goods may have been typed in
      the portal. This warns and refuses nothing, as one paper can come in two deliveries.
    - Parts can be given from it before it is priced: that issue waits as a shortfall (§4), and is posted once the
      delivery is.

## Consequences

- A posted issue from a tablet costs its work order and offers its serial numbers exactly as one from the portal.
- An open exception means the stock shown is not what is on the shelf. The store's stock page says how many are open.
- Goods on the shelf that wait for a price are not in the stock shown, nor in its value, until someone prices them.
- Roles are given for the company or a site today. When they can be given for one store, the rule for who may unlock and
  sign on a tablet must take that store's people in.
