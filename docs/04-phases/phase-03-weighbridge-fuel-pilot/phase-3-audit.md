---
title: "Phase 3 Audit: what was built, who built it, and how well"
area: phases
tags: [phase-3, audit, quality, gaps, evidence]
source: "git history, GitHub Actions runs, local session transcripts (model ids and times only), slice plans, code"
status: baseline
last_updated: 2026-12-12
---

# Phase 3 audit

> [Docs index](../../README.md) › [Phase 3 plan](plan.md) · [Sub-phases](sub-phases.md) · [Tracker](tracker.md) · [Exit review](exit-review.md)

Written by Claude Sonnet 5.5 about its own work, at the owner's request. It is a self-review, not an independent one.

## 1. The short answer

**Mostly well built, poorly written up, and in places marked more complete than it is.**

- Sonnet built everything from P3.6 slice 9b to P3.16a: **88 pull requests** (#363 to #450). Opus built #284 to #362.
- The required test cases are there, and every pull request adding more than 30 lines of product code also added tests.
- The complaint about the tracker is correct. Opus's rows name pull requests, tests and decisions. Sonnet's rows from
  P3.8 on were one or two lines with no pull request numbers.
- One promised feature is missing and was not recorded as missing (the refuel screen, §4.1).
- Most new screens have never been tried in a browser, by a person or by an automated browser test.

## 2. Can the two-week pilot wait?

**Yes, the pilot can be delayed. It cannot be skipped and then counted as passed.**

- The two weeks without paper are the "done when" of P3.16 and the first box of the M2 exit gate
  ([sub-phases](sub-phases.md), [tracker §3](tracker.md#3-exit-gate-m2-pilot-mvp)).
- You already made a decision of this kind: Phase 3 started before Phase 2's exit gate
  ([tracker decision 1](tracker.md#4-decisions-log)). You can do the same for Phase 4, and it should be written in the
  decisions log.
- While it waits: P3.16 and M2 stay open, "Starter is sellable" is not proven, and the fuel baseline on real machines
  needs about three months of real records, so that clock does not start either.
- The risk grows with time: every phase built before a real site uses Phase 3 rests on guesses about how people at a
  quarry work. Phase 4 also asks for a pilot user's check, so the same wait returns there.

## 3. Method, and what it cannot show

| Question | How it was answered |
|---|---|
| Who wrote each pull request | The model ids in the local session transcripts, matched to commit times. Only #363 is mixed (Sonnet 60 %, Opus 39 %) |
| Is each required test case covered | Each `TC-P3-*` id in the plan searched in the test files. This shows the id is mentioned, not that the test is a good one |
| Were promises kept | Each sub-phase's "what gets built" and "done when" compared with the slice plans and, for doubtful points, the code |
| Stability | GitHub Actions runs on `main` |

**Not done:** nobody re-read all of the roughly 20,000 lines of product code Sonnet added. Only the data export, the
demo erase and the message-status webhook were re-read for this audit (no defect found in them). No screen was opened in
a browser.

**About the advisor:** Sonnet called the stronger advisor you gave it 42 times between 2026-12-08 and 12-12. It reviews
plans and finished work, and it did not catch the gaps in §4.1 to §4.3: it judges what it is shown, and nobody showed it
the promises next to the result.

## 4. What is wrong or missing in Sonnet's work

Most serious first.

### 4.1 The refuel screen does less than promised (P3.9)

The plan says: scan the machine's QR code, then show its **last refuel** and **last meter reading** (including shift
entries, carry-over W-8) and its tank capacity. The screen finds the machine (scan included), asks for the figures and
warns when the litres exceed the tank. It shows **neither the last refuel nor the last meter reading**. The slice plan
never recorded this, the carry-over still says "take before P3.9", and P3.9 was marked done.

**Fixed on 2026-12-12**, after this audit: the screen now shows all three. A refuel made on another site is still not
shown, and the portal's part of W-8 stayed open (closed since: #461, #462).

### 4.2 Browser tests are mostly missing

The project's Definition of Done asks for end-to-end tests of critical and field journeys. In Sonnet's share there are
two for fuel (a tank dip, the fuel dashboard) besides the weighbridge reversal. There is **none** for the refuel,
delivery, other fuel use, integrity cases, monthly report, data export, help or message log. These are covered by
component and server tests only. So P3.9's "done when" (the demo refuel runs end to end) is not proven.

**Partly fixed in #452:** the refuel, delivery and other use now run in the browser, and the integrity case since #453. The export, help and
message log followed in #467; only the monthly report has none.

### 4.3 Mutation checks were planned and not recorded

P3.7 and P3.10 ask for a "mutation check per rule" (break the rule on purpose and see a test fail). Only two are
recorded, in the descriptions of #368 and #370; none for the fuel rules. The nightly mutation job covers only the signature and unit code, not Weighbridge, Fuel or Integrity.

**Done in #454:** `tools/ci/rule_mutations.py` breaks each of the 16 weighbridge and fuel rules and requires a test of
the named class to fail. Result on 2026-12-12: 16 of 16 caught. It runs by hand (Docker, about half an hour), not
nightly; the tooling job checks that every rule of the catalog has a mutation that still fits the code.

### 4.4 Defects shipped and fixed afterwards

| Introduced | Defect | Fixed |
|---|---|---|
| #400 | A browser test expected the wrong number format | #405 |
| #437 | `main` went red: the 2-second dashboard timing test took 2.05 s in CI | #438 |
| #441 | Help messages reported the version as "dev" | #450 |
| #443 | The demo company showed 165 false "refuel outside shift hours" alerts | #449 |
| #446 | `main` went red after 23:00 UTC (the test used the wrong day) | #448 |

The nightly job also stayed red on the dependency audit for several days before #445 patched the libraries. It had
already been red during the Opus period.

### 4.5 Smaller gaps

| Sub-phase | Gap |
|---|---|
| P3.11 | Baselines per activity not built (a refuel names no activity). Anomalies link to refuels, not shift entries |
| P3.12 | A case does not show evidence photos (needs your decision: who may see a photo through a case). Fixed since: grouping flags (#458), giving a case to someone else (#457), an assignee who could not read the site's flags (#455) |
| P3.12 | Charts are hand-drawn SVG, not the ECharts library the architecture decision chose |
| P3.14 | Quiet hours not built (TC-P3-NOT-002). No real SMS or WhatsApp provider |
| P3.15 | The demo company took about 7 minutes against a goal of 2; about 4 to 5 since #463, still over. Shifts and tickets in it are a small sample |
| P3.16a | The demo rehearsal script has never been run |
| All of Phase 3 | No user help articles, although the Definition of Done asks for them (none exist for Opus's part either) (first five, fuel and weighing, in #456) |

## 5. The numbers

| Measure | Opus (#284 to #362) | Sonnet (#363 to #450) |
|---|---|---|
| Pull requests | 77 (30 of them refactors) | 88 (2 refactors) |
| Lines added, product code (without refactors) | about 17,700 | about 20,200 |
| Lines added, test code (without refactors) | about 9,400 | about 9,400 |
| Test lines per product line | 0.53 | 0.47 |
| Red `ci` runs on `main` | 3 of 77 | 2 of 88 |

- **Required test cases:** 49 of 51 appear in a test. The two missing are quiet hours (deferred) and the production
  restore drill (needs a server).
- **Rules:** RULE-WB-01 to 07 and RULE-FUEL-01 to 08 are implemented and named in tests. RULE-WB-08 is planned for
  Phase 6.
- **Backend coverage gate** (at least 90 % per assembly, 95 % in total) is enforced by CI, and merges require it.

Line counts are rough and include moved code. They do not measure quality. Nightly runs are not compared: they run once
a day whether or not anyone is working.

## 6. Decisions taken without asking you: please confirm or change

1. A case holding a security or fraud alert cannot be resolved by anyone, because one person alone must not close it.
   If someone should, it needs a two-person step.
2. Savings are measured against a fixed three-month baseline per machine, with a fuel price the company types in.
3. The savings calculator assumes 2 % of fuel and 0.2 % of ticket value. These are estimates, not results.
4. Quiet hours were postponed because every phone message today is critical.
5. Charts were drawn without the chosen chart library.
6. The export is downloaded through the application, not through a link into file storage.
7. Waiting for your acceptance (from both models' work): architecture decisions 0042 to 0045, 0047 to 0049 and 0051 to
   0054 still say "proposed".
8. (#455) A case goes only to someone who may **handle** cases at its site (`integrity.cases.manage`), not merely read
   its alerts: a maintenance planner reads alerts but cannot be given a case, and an executive can be given one but
   cannot resolve it.
9. (waiting) Should a case show its alerts' photos? It would let anyone who can read the case see a photo that only
   those allowed to see the record can open today. Recommended: keep that rule and link to the record.
10. (waiting) A button to make last month's report on demand, for administrators, past months only. It would help a
    sales demo and allow a browser test. Recommended, and not built without a yes.
11. (#460) A `?lang=` link is kept as the person's own choice on a first visit. When the company's default language
    arrives (P1.11), that saved choice will rank above it. Recommended: keep, a person's click beats a company default.

## 7. What Sonnet built, step by step

### P3.6 (end): daily close and delivery notes, #363 to #367

The weighmaster signs the day's totals at the desk; the office sees them, prints a PDF anyone can verify, and sees what
arrived after the close. A delivery note can cover one order's whole day. A browser test runs a reversal from start to
end. Tests: `TicketIssuingTests.DailyClose`, `TicketIssuingTests.Orders`, `ScaleTicketContentsTests`,
`closeDay.test`, `close.test`, `weighbridge-desk.spec`.

### P3.7: weighbridge alerts and accounting export, #368 to #375 ([plan](p3.7-plan.md))

The system now flags: an empty weight far from the truck's registered one, an overload, an indicator photo not taken with
the desk's camera, a truck back too soon, a ticket outside opening hours, too many reversals by one weighmaster, and a forced sale to a
blocked customer. Thresholds are company settings. The flags appear on the ticket's review. A site's tickets export to
CSV or Excel, without prices for people not allowed to see them. The sample weighbridge days are replayed as a check.
Tests: `TicketDetectionTests`, `ReversalRatesTests`, `SiteHoursTests`, `TicketIssuingTests.Rules`, `.Export`,
`.GoldenDays`, `flags.test`, `tickets.test`.

### P3.8: fuel tanks, #376 to #380 ([plan](p3.8-plan.md))

Fuel tanks and tankers, the table that turns a measured depth into litres (with CSV import), the signed opening stock
and the office screens. Tests: `CalibrationTableTests`, `CalibrationCsvTests`, `CalibrationsApiTests`,
`StoragesApiTests`, `OpeningStockApiTests`, `fuel.test`.

### P3.9: fuel work on the tablet, #381 to #400 and #405 ([plan](p3.9-plan.md))

Four signed records made offline: tank measurement, delivery, refuel (signed by two people on one tablet) and fuel for
other uses (approved by the site manager). Each has a security review through the real upload. **Gaps: §4.1, §4.2.**
Tests: `DipCommandTests`, `DeliveryCommandTests`, `DispenseCommandTests`, `OtherUseTests`, `FuelSyncSecurityTests`,
`CoSignedPayloadsTests`, `FuelRecordVectorsTests`, `FuelHub.test`, `signFuel.test`, `fuel-dip.spec`.

### P3.10: does the stock add up, #401 to #404 and #406 to #411 ([plan](p3.10-plan.md))

For each tank and period: opening plus deliveries minus refuels minus closing. A tank difference beyond tolerance raises
an alert and notifies managers, and is updated when a tablet syncs late. Seven fuel alerts: delivery note against the
measurement, refuel bigger than the tank, meter against shift entries, tank variance, refuel with no work since the last
one, refuel outside shift hours, several small refuels. The sample fuel month gives exactly the expected results.
Tests: `ReconciliationTests`, `FuelReconciliationApiTests`, `RefuelPatternsTests`, `FlagNoticesTests`,
`FuelGoldenMonthTests`, `reconciliation.test`.

### P3.11: consumption per machine, #412 to #416 ([plan](p3.11-plan.md))

Litres per hour or per kilometre between two refuels, what is normal for each machine (or its type while there is
little history), an alert on unusual consumption with its explanation, estimates when a meter is broken, totals per
machine, type and site. Tests: `ConsumptionTests` (including 25 % over is caught and 10 % is not), `consumption.test`.

### P3.12: alerts handling and dashboards, #417 to #426 ([plan](p3.12-plan.md))

Cases (open, take, comment, resolve with a reason), an integrity dashboard with 30 and 90 day trends, a ranking visible
only to administrators and executives, a fuel dashboard with a top 10, scatter and heatmap, and a path from an anomaly
to its refuels. #424 and #426 are clean-up. Tests: `FlagsTests.Cases`, `FlagsTests.Dashboard`, `FuelDashboardTests`
(a year in under 2 seconds), `cases.test`, `dashboard.test`, `fuel-dashboard.spec`.

### P3.13: monthly report, #427 to #434 ([plan](p3.13-plan.md))

On the company's calendar a signed PDF is made and announced to executives: fuel saved against the baseline with the
method stated, alerts found and resolved, corrections, signed records, time to decide. It verifies on the public page
and re-running a month gives the same content hash. Tests: `FuelSavingsTests`, `FuelFiguresTests`,
`ReportFiguresTests`, `MonthlyReportContentsTests`, `MonthlyReportIssuingTests`, `MonthlyReportPdfTests`,
`FuelPricesApiTests`, `reports.test`.

### P3.14: SMS and WhatsApp, #435 to #438 ([plan](p3.14-plan.md))

Critical alerts go to phones through a stand-in provider, with a monthly quota, retries, e-mail as fallback, a message
log for administrators and signed delivery reports. Tests: `NotificationsTests.Phone`, `.Callback`, `messages.test`.

### P3.15: export, help, demo, calculator, #439 to #444, #449, #450 ([plan](p3.15-plan.md))

A company downloads all its data as spreadsheet files (a test fails if a new table is forgotten), help messages from the
portal, a demo company with 120 days of history, automatic erasing of expired demos, and a savings calculator. Tests:
`TenantIsolationSuite.Export`, `ExportArchiveTests`, `FeedbackApiTests`, `DemoCompanyTests`, `TenantPurgeTests`,
`export.test`, `help.test`, `roi.test`.

### P3.16a: hardening, #445 to #448 ([plan](p3.16-plan.md))

Library security patches, a weighbridge peak test (50 sites at 60 tickets an hour), a security review of tickets, the
demo script and the draft exit review. Tests: `WeighbridgePeakTests`.

## 8. What to do about it

In this order, none of it needs you:

1. ✅ Done in #451 ([§4.1](#41-the-refuel-screen-does-less-than-promised-p39); the portal's part of W-8 followed in #461): show the last refuel and last meter reading on the refuel screen, including shift entries.
2. Browser tests: ✅ refuel, delivery and other use (#452). ✅ the integrity case (#453). ✅ export, help and message log (#467). Still to do: the monthly report, which is not practical yet: an hourly job makes last month's report only between 07:00 and noon company time, and only when that month has records, so a browser test would need a way to trigger it.
3. ✅ Mutation checks for the weighbridge and fuel rules, 16 of 16 caught (#454).
4. P3.12 case gaps: ✅ who a case can be assigned to (#455). ✅ giving a case to a colleague from the screen (#457). ✅ grouping flags from the screen (#458). Still to do: photos on a case.
5. ✅ First help articles, fuel and weighing, French and English ([08-user-help](../../08-user-help/README.md), #456). Then the office tasks: alerts and cases, ticket reversals, other fuel use (#459). Still to do: screenshots.

From you: confirm §6, run the [demo rehearsal](../../05-quality/demo-rehearsal.md), and provide the hosting provider,
pilot site and tablets.

**A rule for the tracker from now on**, so it does not thin out again: every sub-phase row names its pull requests, what
a user can now do, the tests, and what was **not** done.
