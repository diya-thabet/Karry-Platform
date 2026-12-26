---
title: "Maintenance KPIs: downtime, availability, MTBF, MTTR (kpi-1)"
status: draft
audience: [developers, auditors]
last_updated: 2026-12-16
---

# Maintenance KPIs (`kpi-1`)

The figures of US-P4-MNT-11 and US-P4-ANA-02. Every figure the product shows names the formula version (`kpi-1`), like the
remaining-life formula in [computational engines](computational-engines.md). A change of definition is a new version.
Decided with the advisor on 2026-12-16; **the golden set below still needs an owner or expert check** (TC-P4-MNT-013 says
"expert computation"): until it has one, the tests prove the code matches this page, not that this page matches practice.

## Downtime events

A downtime event is a machine, a start, an end (open while the machine is still down), a **cause** and a **source**.

| Cause | Counts as | In availability, MTTR, MTBF |
|---|---|---|
| `mechanical`, `electrical` | unplanned maintenance downtime `Du` | yes (a *failure* unless it is a shift stoppage: a breakdown, corrective work or a person's own record) |
| `planned_maintenance` | planned maintenance downtime `Dp` | in availability only (no failure) |
| `operational`, `weather`, `no_material` | standby: recorded and listed | **no** |

Sources: a **work order** (one event per work order, unique on the work order: it opens at the start of the work, or at the
breakdown's `reportedAt` when the work order came of a breakdown, and closes at completion or at cancellation; a rework
reopens it and it ends at the next completion), a **shift stoppage** (reason and minutes on a verified entry, placed at the
end of the entry's segment going back by its minutes: an approximation, marked as placed), or a **manual** event
(recorded without an end, it stays open until a person who may record stops says when the machine ran again; the end is
after the start, not in the future, and given once).
A stoppage adds downtime hours but **never a failure**, and a stoppage coded `breakdown` is dropped when the entry's whole
segment window overlaps a maintenance event of the machine. Overlapping maintenance events of one machine are merged
before any figure (a minute counts once).

## The figures, for one machine over a period `[from, to)`

- `T` = the hours of the period (a period still running stops now) the machine was in service (a retired machine is left out; whole period
  otherwise: the registry gives no commissioning date).
- Events are **clipped** to the period; a failure counts in the period where it **started**; an open event runs to the earlier
  of the period's end and now.
- **Availability** `A = (T − Dp − Du) / T` (planned and unplanned hours are shown beside it).
- **MTTR** (mean time to restore) = the sum of the whole durations (even past the period's end) of the failures that started in the period and are **closed** /
  their number: from the machine stopping to the work being completed. An open failure is shown, not averaged.
- **MTBF** = verified operating hours of the period / the number of failures that started in it. The hours are the
  verified entries' hours (`IVerifiedUsage`), never calendar uptime (a machine parked every night would otherwise look
  reliable). No failure, or no hours meter → **"not defined"** with the reason, never zero or infinity. Verified usage lags
  review, so the current month is understated.
- For a type or a site, every figure is computed from the **sums** (of `T`, `Dp`, `Du`, hours, failures), never as an
  average of averages.

## Golden set (TC-P4-MNT-013), December 2026: `T` = 744 h per machine

| Machine | Events | Hours run |
|---|---|---|
| A | planned 10 h; failures of 6 h and 4 h; weather 20 h | 400 |
| B | one failure of 30 h | 300 |
| C | a failure from 30 Nov 22:00 to 1 Dec 04:00 (6 h, 4 of them in December) | 200 |
| D | nothing | 0 (no hours meter) |

| Figure | Result |
|---|---|
| A availability | (744 − 10 − 10) / 744 = **97.31 %**; MTTR (6 + 4) / 2 = **5 h**; MTBF 400 / 2 = **200 h** |
| B availability | (744 − 0 − 30) / 744 = **95.97 %**; MTTR **30 h**; MTBF 300 / 1 = **300 h** |
| C availability | (744 − 0 − 4) / 744 = **99.46 %**; no failure started in December: MTTR and MTBF **not defined** |
| D | availability **100 %**; MTBF **not defined** (no hours) |
| A + B (type) | T = 1488; availability (1488 − 10 − 40) / 1488 = **96.64 %**; MTTR (6 + 4 + 30) / 3 = **13.33 h**; MTBF 700 / 3 = **233.33 h** |
