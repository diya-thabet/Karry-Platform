---
title: "Frontend: workspace, commands and dependencies"
area: architecture
tags: [tutorial, frontend, pnpm, vite, dependencies]
source: "src/frontend/package.json, pnpm-workspace.yaml, vite.config.ts"
status: draft
last_updated: 2026-12-11
---

# Workspace, commands and dependencies

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

## Folders

```mermaid
flowchart TB
    fe["src/frontend"] --> apps["apps: portal, field"]
    fe --> pk["packages: shared code"]
    fe --> e2e["e2e: browser tests"]
    fe --> cfg["eslint.config.js, security-headers.ts, tsconfig.base.json"]
```

The packages are used **as source**: the apps import their TypeScript directly, so there is no package build step.

## Commands (run in `src/frontend`)

| Command | Does |
|---|---|
| `pnpm install` | installs everything |
| `pnpm --filter @karry/portal dev` | portal on port 5173 |
| `pnpm --filter @karry/field dev` | field app on port 5174 |
| `pnpm --filter @karry/ui storybook` | component gallery on port 6006 |
| `pnpm lint` | style rules, zero warnings allowed |
| `pnpm typecheck` | TypeScript checks |
| `pnpm test` | unit and component tests |
| `pnpm build` | production build |

## How the browser reaches the API

In development, Vite forwards `/api` to `http://localhost:5000`. In production a front server does the same. So the app and the API have **the same origin**, and no CORS setup is needed.

```mermaid
flowchart LR
    b["Browser on localhost:5173"] -- "page and scripts" --> v["Vite"]
    b -- "/api/..." --> v
    v -- "forward" --> a["Karry.Host on port 5000"]
```

Use a company address such as `http://demo-carriere-a.localhost:5173`. The first part names the company.

## Dependency rules

Versions are written **once**, in the `catalog` section of `pnpm-workspace.yaml`. A package writes `"catalog:"`.

The workspace also protects against bad packages:

| Setting | Effect |
|---|---|
| `minimumReleaseAge: 10080` | a version must be at least 7 days old |
| `trustPolicy: no-downgrade` | refuses a version with weaker publishing proof |
| `blockExoticSubdeps` | no dependencies from git or web links |
| `allowBuilds` | install scripts are blocked unless reviewed |

So if `pnpm add` refuses a brand-new version, that is **on purpose**. Choose an older one.

## Security headers

`security-headers.ts` defines the page policy (what scripts and connections are allowed). It is used by the preview build and by the browser tests. If a new external address is blocked in the built app but not in development, look there. The public verification page has its own stricter policy.
