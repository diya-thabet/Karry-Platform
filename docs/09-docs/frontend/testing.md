---
title: "Frontend: testing"
area: architecture
tags: [tutorial, frontend, testing, vitest, playwright, fake-api]
source: "apps/*/src/testing, e2e, ci.yml"
status: draft
last_updated: 2026-12-11
---

# Testing the frontend

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

```mermaid
flowchart TB
    u["Unit tests: rules and packages: Vitest"] --> c["Component tests: Testing Library in jsdom"]
    c --> e["Browser tests: Playwright against the real stack"]
```

| Level | Where | Runs |
|---|---|---|
| unit | beside the file, `*.test.ts` | `pnpm test` |
| component | `*.test.tsx` | `pnpm test` |
| accessibility | `packages/ui` stories | `pnpm --filter @karry/ui test:a11y` |
| browser (E2E) | `src/frontend/e2e/tests` | in CI, or `tools/e2e/run.sh` |

## The fake API

Portal component tests do not call a server. `testing/fakeApi.ts` answers like the real API. There is one route file per module in `testing/fake/routes`, over one state object per test.

```mermaid
flowchart LR
    t["test"] --> f["fakeApi with options"]
    f --> app["render App"]
    app --> f
    f --> a["assert on the screen and on the calls sent"]
```

When you add an endpoint call, add it to the fake route too, or the test sees an unknown path.

## Field app tests

They use `fake-indexeddb` (a database in memory) and a fake `FieldEnvironment` (camera, scanner, position).

## Writing a good test

- Test what the **person sees and does**, not internal state.
- Find elements by role and label, as a screen reader would.
- Wait with `findBy...`, never with a fixed sleep.
- Test the failure too: refused, offline, conflict.

Browser tests need the whole stack and are heavy. Privileged users must also complete the second factor in a Playwright test.
