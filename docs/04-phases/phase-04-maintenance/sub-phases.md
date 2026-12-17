---
title: "Phase 4 Execution Plan: Sub-Phases P4.0 – P4.12"
area: phases
tags: [phase-4, sub-phases, execution-plan, maintenance, rul, work-orders, carry-overs]
source: "Phase 4 plan (plan.md) broken into executable steps; entry decision 2026-12-14"
status: draft
last_updated: 2026-12-14
---

# Phase 4 Execution Plan: Sub-Phases P4.0 – P4.12

> [Docs index](../../README.md) › [04-phases](../README.md) › [Phase 4 plan](plan.md) · [Phase 4 tracker](tracker.md)

The [Phase 4 plan](plan.md) says **what** Phase 4 delivers. This file says **in which order**, and what already exists
from Phases 1 to 3 that each step builds on. Live status is in the [tracker](tracker.md).

## 0. Can Phase 4 start? (entry decision)

**Yes, the build can; Phase 3 is not finished.** The owner, 2026-12-14: "make the advisor take a decision and continue,
make sure that everything is well designed and if find yourself u cannot take decision go to the next phase and keep
these things undone and mention them as u did before (what we carried from phase n to the phase n+1)".

| Question | Answer |
|---|---|
| Is Phase 3's exit gate (M2) passed? | **No.** Two weeks at a pilot site without paper have not happened. |
| Does that block the build? | No. Maintenance builds on assets, meters, shift entries, verification, sync, signing, notifications and imports, which are built and tested. |
| What is the risk? | Work orders and the mechanic app are designed without having watched a workshop. Keep thresholds, lists and lives as data; hold the same usability session as the weighbridge before the screens are called final. |

### Carried from Phase 3 (and before) into Phase 4

None of these blocks the Phase 4 build. Each stays open until someone does it.

| # | Carried item | What it needs |
|---|---|---|
| C-1 | P3.16b and the M2 gate: two weeks at a pilot without paper | Hosting, a pilot site, tablets |
| C-2 | The site map has no background (UI review W-9) | The hosting choice; then permission to download map data |
| C-3 | No browser test of the monthly report | A way to make the report on demand (C-5) |
| C-4 | Photos on an integrity case | Owner's yes (recommendation: no; link to the record) |
| C-5 | "Make last month's report now" button | Owner's yes (recommendation: yes) |
| C-6 | Whether `?lang=` on a link outranks a future company default | Owner (recommendation: keep it) |
| C-7 | A demo company takes 4 to 5 minutes against a goal of 2 | A shorter history, or another way of sending |
| C-8 | Arabic, Maninka and N'Ko wording is a draft | A native reader |
| C-9 | Help articles have no screenshots | A running demo to capture |
| C-10 | P1.15, P1.17, P1.18b, P2.12b and the Phase 2 exit gate | Real tablets, hosting, a pilot |
| C-11 | Seven green nightly runs; `purge-demos` scheduled; `VITE_RELEASE` set; website links with `?lang=` | Deployment |
| C-12 | Rated lives and lead times of the wear parts (open question 9) | The pilot's planner; until then drafted values marked as such |
| C-13 | Phase 4's own exit gate (all three boxes) | A pilot planner and workshop |
| C-17 | Recalculate remaining life as soon as an entry is approved, not only nightly (MNT-04 AC3 for alerts) | A fan-out contract in Verification |
| C-19 | Photos on a work order (MNT-08 AC2) | P4.7, with the mechanic's photos |
| C-20 | The device signature of a completion and its verification (MNT-09 AC3) | P4.7 |
| C-21 | Cost per asset per period for finance (MNT-10 AC2) | Phase 7 |
| C-37 | Production loss of a grouped stop (MNT-14 AC2) | When machines carry a nominal rate |
| C-36 | Grouping across a plant line (MNT-14 AC1) | When machines are placed on lines |
| C-35 | Criticality filter of the maintenance overview (ANA-02 AC2) | When machines carry a criticality |
| C-34 | PM compliance % (ANA-02 AC1) | When a plan's work order carries a due date |
| — | Owner or expert check of the golden set of `kpi-1`; mutation score of the grouping rule, at least 75 % | The pilot's planner; P4.12 |
| C-38 | Who is told of a new upgrade request (the events are raised; nothing is sent) | Owner |
| C-32 | Signed verification on the portal, if it needs a trust-layer decision | P4.7 slice 7 |
| C-31 | Assigned-only mechanics on the tablet | When a company asks |
| C-30 | A downtime event from the breakdown flag | P4.8 |
| C-29 | A planner makes a preventive work order now, from the due list | With the portal slice or when asked |
| C-28 | Preventive plan days counted in the site's time (today UTC dates) | When sites carry a time zone in the contracts |
| C-25 | Parts kit of a plan task as planned parts on the work order | Phase 5 (stock) |
| C-26 | A lead for generating preventive work orders apart from the due-soon window | When a company asks |
| C-27 | A plan task that depends on two meters of one machine | When a company asks |
| C-23 | Notice of scheduled work to the assigned mechanics only (today every mechanic of the site hears) | P4.7, where the mechanic flow knows its people |
| C-22 | A company default hourly rate for work orders (MNT-10 AC1 says the company's rate; it is typed with the costs for now) | A setting, with the portal's cost form |
| C-18 | The purchase request as a PDF (MNT-13 AC1 says PDF/Excel; Excel is done) | A PDF library decision, with the reports' print layout |
| C-16 | Severity of the material per site, the factor δ (MNT-06, a Should); it is 1 meanwhile | Later in Phase 4 |
| C-15 | After a meter repair, show the difference between the estimate and the real reading (MNT-05 AC2) | P4.4, with stored figures |
| C-14 | Default daily use per type of machine, for a machine with less than 7 days of verified usage (MNT-04 AC2) | The pilot's planner; until then no figure is shown |

## 1. What already exists

| Phase 4 needs | It is here as |
|---|---|
| Verified usage | Shift entries and `verification.review_item_approved`, `_auto_approved`, `_corrected`, `_second_approved` (the plan's `ShiftEntryVerified` does not exist) |
| Failed, repaired and replaced meters | Meter status and meter events (`Failed`, `Repaired`, replaced, reset) |
| Operating days | Site shift patterns and non-working days |
| Downtime causes | Stoppage reasons of a shift end (`breakdown`, `weather`, `no_material`, `no_operator`, `other`) |
| Roles | `maintenance-planner`, `mechanic`, `storekeeper`. No workshop chief: the site manager or planner verifies |
| Selling it | Plans and entitlements (`IEntitlementResolver`); the trial is the Professional plan |
| Offline and signed work | Sync commands, device signatures, `ISyncSource` collections |
| Alerts to people | Notifications, with SMS and WhatsApp |

## 2. Order

Each sub-phase is finished, tested and merged before the next. P4.5 and P4.6 were swapped on 2026-12-15: a plan's next due date is computed from the last completed preventive work order, so the work orders come first ([why](p4.5-plan.md)). A slice plan (`p4.N-plan.md`) is written when it starts.

| # | Sub-phase | Stories | Done when |
|---|---|---|---|
| P4.0 | Entry, carry-overs, [ADR-0055](../../adr/0055-maintenance.md) | — | This file, the tracker and the ADR are merged |
| P4.1 | Component catalogue, seeded library, Excel import | MNT-01 | A planner keeps the list of wear parts in the portal |
| P4.2 | Installed base and achieved life | MNT-02, MNT-03 | A part is put on a machine, taken off, and its life shown |
| P4.3 | Remaining life: engine, fallback estimate, abrasion | MNT-04, 05, 06 | Golden examples and property tests pass; recomputed on verified usage and nightly |
| P4.4 | Procurement alerts and purchase request | MNT-12, 13 | An alert appears once, at the boundary |
| P4.5 | Work orders in the portal, with costs | MNT-08, 10 | The life cycle runs, costs masked where the role says |
| P4.6 | Preventive plans | MNT-07 | A plan shows what is due, and makes work orders |
| P4.7 | Mechanic flow offline, and breakdown request | MNT-09, MNT-08 AC3 | A mechanic completes a work order offline; an operator reports a breakdown |
| P4.8 | Downtime and KPIs, with their definitions | MNT-11, ANA-02 | Availability, MTBF, MTTR match a golden set |
| P4.9 | Grouped stops | MNT-14 | A stop is proposed with what it sacrifices |
| P4.10 | Wear charts | ANA-01 | Trajectory and remaining-life bars |
| P4.11 | Preview for Starter companies | GRW-01 | A Starter company sees its own figures and can ask |
| P4.12 | Hardening | — | Mutation checks on remaining life and grouping; browser tests of the mechanic and breakdown journeys; help |
