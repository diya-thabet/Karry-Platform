---
title: "Demo Rehearsal: the Five-Step Script on the Demo Company"
area: quality
tags: [demo, rehearsal, sales, p3-16]
source: "Phase 3 plan §10.8; P3.16a slice 5"
status: draft
last_updated: 2026-12-11
---

# Demo rehearsal

> [Docs index](../README.md) › [05-quality](README.md) · [Phase 3 plan §10.8](../04-phases/phase-03-weighbridge-fuel-pilot/plan.md#108-demo-script) · [ADR-0054](../adr/0054-demo-companies.md)

The sales demo has five steps. This page says, for each, where it is in the product, what data it needs, and whether
the generated demo company has that data today. **It has not been run in a real browser yet**: that run needs a person
at the screen (the owner), and the result is written in the last column.

Make the company: `Karry.Host demo-company` (about 7 minutes; it prints the slug), then sign in as its administrator.

| # | Step | Where | Data it needs | In the generated company today | Rehearsed |
|---|---|---|---|---|---|
| 1 | The weighmaster issues a ticket with the indicator photo, prints the thermal ticket, scans the QR | Desk mode of the field app | A weighbridge desk, a truck, a customer, a price list, a number block | 🟡 site `CAR-HAUT` has the product, price, four trucks and past tickets, but no customer (add one first, or issue without); the desk used on the day is your own device, enrolled and given its number block | ⬜ |
| 2 | Reversal with the controller's countersignature | Desk, then the portal's `/weighbridge/reversals` | A ticket from step 1 and a second person | ✅ tickets to reverse; no reversal is in the history, so the live one is the only one | ⬜ |
| 3 | Offline refuel with two signatures; a dip shows a variance; the alert reaches WhatsApp | Field app, then `/assets/fuel`, phone | Tanks, machines, dips, a phone channel | ✅ fuel history with seeded anomalies; a demo company sends no phone message, so show the in-app notice, or use a non-demo company with `Notifications__Messaging__Fake=true` | ⬜ |
| 4 | The executive opens the integrity dashboard and drills from a fuel anomaly to the refuels and shift photos | `/assets/integrity/dashboard` | Flags, refuels, shift photos | 🟡 flags, refuels, and shifts around each machine anomaly. The photos are stand-ins with no image behind them: check in the rehearsal what the screen shows | ⬜ |
| 5 | The monthly integrity and savings report as a PDF | `/reports` | A closed month | 🟡 the monthly report job makes last month's report in the morning hours (07:00 to noon on the company's clock) once the company has the figures; check it exists before the demo | ⬜ |

## What to do before a real demo

1. Run the five steps once in a browser, tick the last column, and note what failed here.
