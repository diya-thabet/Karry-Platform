---
title: "Frontend: the office portal"
area: architecture
tags: [tutorial, frontend, portal, routing, providers]
source: "apps/portal/src: main.tsx, App.tsx, router.tsx"
status: draft
last_updated: 2026-12-11
---

# The office portal

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

Folder: `src/frontend/apps/portal/src/`.

## Start-up

```mermaid
flowchart TD
    m["main.tsx"] --> e["error tracking"]
    e --> l["choose language: saved, then browser, then French"]
    l --> q{"Address is /verify?"}
    q -- "yes" --> v["VerifyApp: public, no sign-in"]
    q -- "no" --> s["sign in with Keycloak"]
    s --> c["create the API client"]
    c --> app["render App"]
```

## The providers around every screen

A **provider** hands something to all components inside it. Outermost first:

```mermaid
flowchart TB
    a["AuthProvider: who is signed in"] --> b["ApiProvider: the API client"]
    b --> c["I18nProvider: translations"]
    c --> d["ThemeProvider and LanguageDirection"]
    d --> e["ToastProvider and ErrorDialogProvider"]
    e --> f["SupportVisitProvider"]
    f --> g["FlagsProvider: feature switches"]
    g --> h["QueryClientProvider: server data cache"]
    h --> i["RouterProvider: pages"]
```

## Company users and operators

```mermaid
flowchart TD
    u["Signed-in user"] --> o{"Platform operator?"}
    o -- "no" --> co["Company portal"]
    o -- "yes" --> v{"In a support session?"}
    v -- "yes" --> sup["Company screens, read-only, with a banner"]
    v -- "no" --> con["Operator console: companies"]
```

A support visit gets a **new, empty cache**, so data from one company can never show in another.

## Routes

All routes are in `router.tsx`. The sidebar sections are in `shell/sections.ts`. A section without a real page shows a "coming soon" placeholder.

| URL starts with | Screen | Folder |
|---|---|---|
| `/` | home | `home` |
| `/sites` | sites and shifts | `sites` |
| `/assets` | machines, holds, integrity, fuel | `assets`, `holds`, `integrity`, `fuel` |
| `/weighbridge` | tickets and reversals | `weighbridge` |
| `/sales/orders` | orders | `sales` |
| `/review` | review queue, board, history | `verification` |
| `/reports` | reports | `reports` |
| `/audit` | audit log | `audit` |
| `/notifications` | my notices | `notifications` |
| `/settings/...` | company, users, roles, tablets, plan, imports, catalogs, rules | `settings` and the business folders |
| `/operator` | operator console | `operator` |

## Folder pattern

```mermaid
flowchart LR
    f["feature folder, for example materials"] --> p["page components"]
    f --> h["hooks and API calls"]
    f --> t["tests beside the files"]
```

## Add a page

1. Create the component in a feature folder.
2. Add a route in `router.tsx` (and to `routeTree`).
3. Add a link in the navigation or the settings page.
4. Show it only to people who may use it (`useAccess().can("...")`).
5. Add every text to all language catalogs.
6. Add fake API routes in `testing/fake/routes` and a test.
