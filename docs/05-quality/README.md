---
title: "Quality Engineering"
area: quality
tags: [quality, testing, qa, definition-of-done, acceptance-criteria]
source: "created 2026-10-21"
status: baseline
last_updated: 2026-11-03
---

# 05-quality — Quality Engineering

> [Docs index](../README.md)

How we prove the software works. The binding testing rules for agents are in [llm_guidelines.md §7–§9](../00-llm/llm_guidelines.md#7-testing-policy-the-most-important-section).

| File | Purpose |
|---|---|
| [testing-strategy.md](testing-strategy.md) | Test levels, tools and rules (property, mutation, golden datasets, isolation, offline E2E, AI evals) |
| [delivery-framework.md](delivery-framework.md) | Sprint cadence, Definition of Ready, Definition of Done (story & phase), capacity, test level summary, branching & releases |
| [cross-cutting-acceptance-criteria.md](cross-cutting-acceptance-criteria.md) | CC-01…CC-18: criteria implicitly part of every story |
| [defect-severity-and-triage.md](defect-severity-and-triage.md) | Sev-1…Sev-4 definitions, response and fix targets |
| [test-environments-and-devices.md](test-environments-and-devices.md) | Environments, test data & anonymisation, field device matrix |
| [translation-review.md](translation-review.md) | Status of each language (fr, en, ar, emk, nqo), native-speaker review steps, glossary, keys waiting for review |
| [security-testing.md](security-testing.md) | Security headers of the API and apps, page policy, the E2E policy guard, the nightly OWASP ZAP baseline, findings (the production map's missing worker) |
| [code-health.md](code-health.md) | CodeScene: targets, the pull request gate and what fails it, reading the whole analysis, the code health backlog |
| [load-testing.md](load-testing.md) | k6 suite (`tests/load/`): 500 signed tablets, TC-P1-TEN-005 (0 leaks), spike; how to run, thresholds, results, findings (one connection pool per process) |
| [ticket-security-review.md](ticket-security-review.md) | Ticket immutability and the reversal workflow: each claim with the test that proves it (P3.16a) |
| [ui-ux-review.md](ui-ux-review.md) | HCI review of the portal and field app (Hick, Fitts, Gestalt, Nielsen, WCAG): findings UX-01…UX-27 with status, **binding design rules for every new screen**, results |
