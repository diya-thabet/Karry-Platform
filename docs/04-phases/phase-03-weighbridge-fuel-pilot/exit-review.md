---
title: "Phase 3 Exit Review (M2 Pilot MVP): Draft"
area: phases
tags: [phase-3, exit-review, m2, gate, evidence, pilot]
source: "P3.16a slice 6; exit gate in plan §10.9 and sub-phases §P3.16"
status: draft
last_updated: 2026-12-11
---

# Phase 3 exit review (M2): draft

> [Docs index](../../README.md) › [Phase 3 plan](plan.md) · [Sub-phases](sub-phases.md) · [Tracker](tracker.md) · [P3.16 plan](p3.16-plan.md)

**Status: draft, no decision yet.** Written at the end of P3.16a (local stack and CI). The weighbridge, fuel, dashboards,
report, messages, export and demo company are built and proven in CI. The gate itself is a promise about a pilot site that
has run two weeks without paper, and nothing of that has happened: it needs production (P3.16b), which needs the
Phase 1 and 2 carry-overs and three owner inputs.

**Recommendation for now: _Go_ for P3.16b as soon as the owner inputs arrive; _No-go_ for declaring M2.**

## 1. Exit gate checklist ([plan §10.9](plan.md#109-exit-gate-m2--pilot-mvp), [tracker §3](tracker.md#3-exit-gate-m2-pilot-mvp))

| Box | Status | Evidence / what is missing |
|---|---|---|
| Pilot site runs two consecutive weeks without paper for shifts, fuel and tickets | ⬜ | Needs production, the pilot site and its onboarding (P3.16b) |
| Zero data loss; no Sev-1 in the pilot weeks; Sev-2 within SLA | ⬜ | Pilot weeks. In CI: the 72 h offline test, the shift change burst and the weighbridge peak lose nothing; ledgers verify after each load |
| Fuel baseline for 80 % of the pilot machines | ⬜ | Needs three months of the pilot's fuel records. The baseline engine and its golden datasets are proven (P3.11); the demo company replays 120 days to show it |
| Pilot customer agrees to convert or to a case study | ⬜ | Commercial; the savings calculator (`/operator/roi`) has assumptions to confirm with the pilot's figures |
| Starter plan published with price book; MSA, DPA, SLA templates | ⬜ | Owner (price book and legal templates); support response times per plan are an owner input |

## 2. What is proven without a pilot

| Area | Evidence |
|---|---|
| Weighbridge at its peak | `WeighbridgePeakTests`: 50 sites × 60 signed tickets, every one stored once, each site's numbers unique and without a gap; measured 59 tickets a second against 0.83 needed ([load testing L-9](../../05-quality/load-testing.md)) |
| Ticket immutability and reversals | [Ticket security review](../../05-quality/ticket-security-review.md): every claim has a test, no defect |
| Dashboard on 12 months | `FlagsTests.A_year_of_a_sites_flags_is_counted_in_under_two_seconds` (50,000 flags, one site) |
| Tenant isolation | The isolation suite seeds tickets and reversals for one company and probes them as another |
| Field offline | 72 h offline test and the shift change burst (nightly, Phase 2) |
| Public pages and API scan | ZAP baseline: the only anonymous page is the verification page; the contract scan covers every endpoint |
| Dependencies | The nightly audit (npm, NuGet, Trivy) is clean since the December advisories were patched (#445) |
| Demo | `Karry.Host demo-company` makes a company with 120 days of fuel records, shifts around the machine anomalies and some weighbridge tickets through the real upload (about 7 minutes at first, 4 to 5 since #463; the 2-minute goal is not met) |

## 3. Not proven, and why

| Item | Why |
|---|---|
| Production: HA PostgreSQL, PITR, multi-AZ, WAF, backups, alerting, status page, restore drill (TC-P3-OPS-002, RTO 4 h) | P3.16b; needs a hosting provider (P1.17) |
| The desk and the field apps on real tablets and indicators | Carry-over P1.15; the usability session of P3.5 |
| The demo script in a real browser | [Demo rehearsal](../../05-quality/demo-rehearsal.md): written, not yet run |
| Messages to real phones; quiet hours | Provider and templates are owner inputs; quiet hours deferred |
| Native review of the French, Arabic and N'Ko texts | Owner or translators ([translation review](../../05-quality/translation-review.md)) |
| Nightly green for seven days | The nightly failed on npm advisories until 2026-12-11; count from the next green run |

## 4. Owner inputs that unblock P3.16b

1. A hosting provider (P1.17), then staging (P1.18b).
2. A pilot customer, its site, and a cut-over date.
3. Tablets and an indicator-capable weighbridge desk for the real-device run.
4. SMS and WhatsApp provider and templates; message quota per plan; support response times per plan.
5. The price book and the MSA, DPA and SLA templates.
