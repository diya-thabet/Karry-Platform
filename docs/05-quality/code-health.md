---
title: "Code Health: CodeScene Targets, How to Read the Analysis, and the Backlog"
area: quality
tags: [code-health, codescene, sonarcloud, refactoring, hotspots, technical-debt, quality-gates]
source: "Owner request 2026-11-28 (sub-phase P3.Q)"
status: live
last_updated: 2026-11-28
---

# Code health

> [Docs index](../README.md) › [05-quality](README.md)

CodeScene scores every file from 1 to 10 on 25+ factors (complex methods, long methods, complex conditionals, deep
nesting, argument lists, duplication, file size). SonarCloud covers bugs, vulnerabilities and security hotspots;
CodeScene covers how expensive the code is to change. Both run on every pull request.

## 1. Targets (owner, 2026-11-28)

| Measure | Target | First analysis (28 Nov) | Latest |
|---|---|---|---|
| Red code (health below 4) | none | 1.4 % (`fakeApi.ts` 2.84) | none |
| Every hotspot | 9 or more | 2 refactoring targets | see §3 |
| Average code health | 9.5 or more | 9.25 | 9.37 (after P3.Q steps 1–3) |
| A pull request | never lowers code health | — | enforced by the gate (§2) |

## 2. The pull request gate

Profile *The Bare Minimum (Minimal Safety Net)*, posted as a check run and a comment on every PR; the merge guard
blocks on it like any check.

- **Prevent hotspot decline:** a file that changes often may not get worse, and *Overall Code Complexity* counts for
  the whole file: a file holding many types fails even when every method improves; split it, one type per file.
- **New code is healthy:** every new file must score **10.0**. Moved code is new code: moving or splitting is not
  enough, the moved code must be simplified too.
- **Enforce critical rules:** no *Bumpy Road* (several nested condition blocks in one function), no *Brain Method*.

What fails a new file in practice:

| Finding | Threshold seen | Fix used |
|---|---|---|
| Excess Number of Function Arguments | 5 or more (a `CancellationToken` counts) | a context record (`SignedCall`, `RecordKey`), `[AsParameters]` service records on endpoints |
| Complex Conditional | 3 or more logical operators in one condition | named sub-checks, a list of predicates (`tests.All(...)`) |
| Complex Method | cyclomatic complexity about 9 or more | accept-then-write handlers, one function per case |
| Large Method | about 70 lines | split by step (map endpoints per group) |
| Nested functions (TypeScript) | their complexity counts in the enclosing function | top-level functions, not handlers declared inside a module function |
| String Heavy Function Arguments / Primitive Obsession | many `string` parameters in one file | union types (`Method`), objects instead of IDs, one generic function |

## 3. Reading the whole analysis

The PR check shows only what a change touches. The project's analysis (hotspots, health per file) is on codescene.io;
without an API token it is read from the owner's signed-in session in the app's browser pane. The results pages load
JSON the page itself can fetch (the job number changes with each analysis; the dashboard redirects to the latest):

- `/projects/88453/jobs/<job>/results/code/hotspots/systemmap.json`: every file with `high-resolution-score` (its
  health), `revs`, `is-hotspot`, `refactoring-target-type`, `friction`;
- `/projects/88453/jobs/<job>/results/code/biomarkersdetails.json?team=`: the findings of the hotspots, with the
  functions and lines.

**Owner action pending:** in CodeScene, *Exclusions & Filters*: `**/Migrations/**`,
`src/frontend/packages/api-client/src/schema.ts`, `tests/load/lib/crypto.gen.js`, `spikes/**`, then re-run the
analysis. Generated files lower the average without being debt (16 of them are below 9).

## 4. Backlog (analysis of 28 Nov, job 8644925)

Done in P3.Q: the portal's fake API (2.84 → 10.0, #291), `ShiftEntries` (7.60, #292), `IdentityModule` (8.34, #293),
the seven Excel imports on a shared `RowReader` and `ImportPlanner` (step 4).

Next, in this order:

1. **Hotspots:** `TenantIsolationSuite.cs` 7.16 (step 5, #295: seeds through one insert helper, attack values as tables);
   `EndpointAuthorizationTests.cs` 8.96, `IdentityInfrastructure.cs` 9.60, portal `ErrorDialog.tsx` 9.66 and field
   `App.tsx` 9.66 (step 6: checks per endpoint kind, registration in groups, dialog actions and home screen as
   components); `ShiftEntryHandlersTests.cs` 8.92 and field `App.test.tsx` 9.54 (step 8: `StartOptions`/`EndOptions` instead of up to 12
   arguments, 107 calls rewritten by a parser; the untranslated-text check as named predicates).
2. **Product code below 8:** done in step 7 (#297): `packages/crypto/src/envelope.ts` 6.12, `Organization.Domain/Sites.cs`
   6.40, `Trust.Contracts/SignatureEnvelopes.cs` 6.40 (envelope rules as ordered named checks, site validation over
   `SiteFields`); step 9 (#299): field `shiftRules.ts` 7.22, `Sync.Domain/Inbox.cs` 7.28,
   `Materials.Application/Materials.cs` 7.33; step 10 (#300): `Sales.Domain/Customers.cs` 7.55,
   `Weighbridge.Domain/Trucks.cs` 7.55; step 11 (#301, CodeScene's PR check): `DeviceAuthentication.cs` 7.91 → 10,
   `FieldMasking.cs` 7.87 → 10, `EntryReading.cs` 7.79 → 10, `SyncBlobs.cs` 7.55 → 10, `Push.cs` 7.55 → 9.69 (named
   steps; context records such as `Walk`, `Subscriber`, `PushAlert`; init-only query records instead of 9–10 positional
   arguments); step 12: `Assets.Application/Assets.cs` 7.56 (search query record, named label, photo, meter, move and
   restore rules), `Sync.Application/SyncUploads.cs` 7.97 (an `Upload` context record; quarantine, handling, settle and
   evidence checks as steps), portal `SalesPages.tsx` 7.96 (one `useVersionedSave` hook for customers and products,
   request builders hoisted, long forms split into parts); CodeScene's PR check on #302: `Assets.cs` 8.67,
   `SyncUploads.cs` 9.10. Step 14 (#304): the constructor over-injection: `AssetOperations` split into
   `AssetOperations` (register), `AssetLabelOperations`, `AssetPhotoOperations` and `AssetCompany` (11 services → 6
   at most); `SyncUploads` split into the batch and `SyncCommandRunner` (10 → 7). `SyncUploads.cs` reached 9.39;
   `Assets.cs` stayed at 8.67, so its remaining smells need the analysis details (not over-injection).
3. **Product code 8 to 9** (about 45 files): module by module, when a feature touches them (the gate keeps them from
   getting worse in the meantime).
4. **Tests below 9:** step 13 (#303): `ShiftEntryHandlersTests.cs` 8.92 → 9.39 (the seeded anomaly test on an
   `AnomalyPlanter` with the same random draws in the same order; `SignedContext` and `Tablet` records). Step 15:
   `tests/load/shift-change.js` 7.86 (setup, signing, pull, entries and batches as functions; checked by a manual run
   of the nightly load suite), `ArchitectureTests/TypeRules.cs` 8.03, portal `operator.test.tsx` 8.55,
   `AssetImportsTests.cs`, `PresignedChecksumTests.cs`, `EntryPhotosTests.cs` 8.82. The portal's eight copies of
   the untranslated-text scan and the accessibility check use `src/testing/localization.ts` (`untranslatedTexts`
   with each test's root, skipped elements and data rule; `seriousViolations`).
   
   **Generated code:** `src/frontend/packages/api-client/src/schema.ts` is a hotspot only because it is regenerated
   (`pnpm --filter @karry/api-client generate`) with every API change, and `check:generated` fails CI if it differs
   from the generator's output. It is never refactored by hand: it is excluded in CodeScene (*Exclusions & Filters*).
5. **Tooling below 9:** step 16: `tools/demo/generate_shifts.py` 6.91, `generate_fuel.py` 7.05,
   `generate_weighbridge.py` 7.31 (one class per site with small steps; the output is byte-identical for every seed, checked
   against outputs recorded before the change, so the golden vectors hold), `tools/demo/fuel_oracle.py` 8.56,
   `tools/ci/coverage_gate.py` 8.38, `tools/docs/check_links.py` 8.91 (old and new compared on a fixture of broken links
   and on the docs), `tools/i18n/nko_from_latin.py` 8.29 (all 1825 messages spelled the same; no N'Ko typed by hand). The
   fuel generator now refuses fewer than 4 machines with a clear error (it crashed with `IndexError`). Left:
   `deploy/keycloak/upgrade_realm.py` 8.15 and `deploy/observability/verify_stack.py` 8.71, which only run against the
   Keycloak or observability stack (`KeycloakLoginTests` runs the first on CI; locally `python3` is the Store stub).
