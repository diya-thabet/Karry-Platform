---
title: "ADR-0060: Transfers between stores: value on the road, discrepancies and signatures"
area: adr
tags: [inventory, stock, transfers, waybills, offline, signatures, valuation, phase-5]
source: "Phase 5 sub-phase P5.5"
status: proposed
last_updated: 2026-12-24
---

# ADR-0060 — Transfers between stores: value on the road, discrepancies and signatures

> [Docs index](../README.md) › [adr](README.md)

- **Status:** Proposed (2026-12-24, P5.5)
- **Date:** 2026-12-24
- **Deciders:** Product owner, software architect
- **Related:** US-P5-INV-09, 10, 11; C-46, C-50, C-55, C-58; [ADR-0036](0036-integrity-rules-and-flags.md) (flags),
  [ADR-0056](0056-inventory.md), [ADR-0057](0057-stock-ledger.md), [ADR-0058](0058-issues-returns-adjustments.md),
  [ADR-0059](0059-store-tablet.md), [P5.5 plan](../04-phases/phase-05-inventory-warehouses/p5.5-plan.md)

## Context

Parts leave one store and reach another hours or days later. In between they belong to the company but to no store. What
arrives can differ from what left, and each side signs where there may be no network.

## Decision

1. **What is on the road belongs to the transfer, not to a store.** The story speaks of an "in transit" virtual
   warehouse. A real store row for it would blend the averages of unrelated transfers, could mix currencies in one
   balance (ADR-0057 §4), and would show in store lists, plan limits and tablet downloads. So append-only transit
   entries, per transfer line, hold quantity, value and currency. They are written in the same transaction as the stock
   entries of the stores. What is left of a transfer that arrived with differences (`disputed`) is its discrepancy; the
   entries need no state of their own.
2. **Value.** Goods leave at the sender's average, by the rule of an issue (ADR-0058 §1), and enter the receiver at
   exactly that value. A part of a line takes its share, and the last part takes all that is left.
3. **A transfer is its own document** (`TR-2026-0001`), with its own kind in the ledger. It is not a goods receipt: no
   price is typed, and an item archived while on the road can still be received.
4. **A serial number on the road is still the company's.** Receiving the same number elsewhere is refused, and the
   serial finder says it is in transit.
5. **Preparing is done online and gives the number.** It names both stores, the lines, the carrier, the vehicle, the
   driver and the expected arrival. It reserves nothing: stock is checked at dispatch.
   What leaves is the quantity in base units counted when it was prepared; the document also keeps what was typed. A prepared transfer can be
   cancelled; a dispatched one cannot. Only the signing of the dispatch and of the receipt works offline, so a tablet
   never gives a number.
6. **One receipt for each transfer.** For every line the receiver says what arrived in good condition, what is damaged
   and what is missing, and the three add up to what was sent.
   - What is good enters the stock.
   - What is damaged or missing stays with the transfer as `discrepancy`.
   - What came on top is recorded and moves nothing until it is settled: it has no known value.
7. **A discrepancy is settled** by one of: it arrived later (into the receiver), it went back (into the sender), or it is
   written off with a reason. Whoever signed the dispatch or the receipt does not settle it. Something extra is
   closed with a reason; an adjustment (ADR-0058 §8) puts it in the stock, where its cost can be given.
8. **Signed facts are never refused for coming in an odd order.** A signed receipt carries its own lines. When its
   dispatch is not known yet, or was short of stock, it waits and is posted afterwards. A signed dispatch that the stock
   cannot cover waits as a signed issue does (ADR-0059). A second signed receipt of the same transfer is kept and shown,
   and posts nothing.
9. **Two currencies are refused when preparing,** and checked again at dispatch. If a site's currency changes while goods
   are on the road, the receipt waits. No exchange rate is guessed. Whether transfers between currencies are wanted is an
   owner decision.
10. **Who.** Reading either store is enough to read the transfer; costs are masked as elsewhere. Preparing and
    dispatching need `inventory.stock.transfer` on the sender (tenant administrator, site manager, storekeeper);
    receiving needs `inventory.stock.receive` on the receiver. Settling needs `inventory.transfers.settle` on either
    store (tenant administrator, site manager). The sender chooses the receiver from a list with the names and sites of
    stores only, never their stock.
11. **Plan and stores.** Transfers need `inventory.multi-store` (ADR-0056) to be prepared. One already prepared can be
    finished whatever the plan has become. Quarantine stores neither send nor receive (C-55 stays carried). A store with
    an open transfer, in or out, is not archived.
12. **Alerts are integrity flags** (ADR-0036): `RULE-INV-02` for a transfer more than two days (a setting) past its
    expected arrival, `RULE-INV-03` for any discrepancy. There is no separate case engine.
13. **The nightly check** adds: for each transfer line, what was dispatched equals what was received, plus what is on the
    road or in discrepancy, plus what was settled, for quantity and value.
14. **Two carried items are settled beside transfers, not as transfers.**
    - Moving stock between bins, and placing stock that has no bin (C-50), changes no value and needs no plan feature. It is its own append-only document (`bin_moves`) and writes no ledger entry: neither the quantity a store holds nor its value changes, so the balance still equals the sum of the ledger. Store tablets are told of it from the document, since their downloads otherwise follow the ledger.
    - The currency of a site or company cannot change while its stores hold stock or have goods on the road (C-46).
      Organization and Tenancy define the question in their contracts and Inventory answers it, since Inventory already
      depends on them.

## Consequences

- The company's stock value is what the stores hold plus what is on the road; reports must add both.
- A discrepancy can stay open for long; the flag keeps it visible.
- A company with sites in two currencies cannot move stock between them in Karry yet.
