---
title: "Frontend tutorial: index"
area: architecture
tags: [tutorial, frontend, react, typescript]
source: "src/frontend on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Frontend tutorial

> [Docs index](../../README.md) › [09-docs](../README.md) › frontend

The frontend is written in **TypeScript** with **React 19**, built by **Vite**. It is a **pnpm workspace**: two apps that share small packages.

```mermaid
flowchart TB
    portal["apps/portal: office website"]
    field["apps/field: tablet app, works offline"]
    api["api-client"]
    auth["auth"]
    crypto["crypto"]
    offline["offline"]
    i18n["i18n"]
    ui["ui"]
    obs["observability"]
    portal --> api
    portal --> auth
    portal --> i18n
    portal --> ui
    portal --> obs
    field --> api
    field --> crypto
    field --> offline
    field --> i18n
    field --> ui
    field --> obs
    offline --> crypto
```

| # | Page | What it answers |
|---|---|---|
| 1 | [Workspace](workspace.md) | Folders, commands, dependencies |
| 2 | [Shared packages](shared-packages.md) | What does each package give me? |
| 3 | [The portal](portal.md) | How the office website starts and routes |
| 4 | [Data fetching](data-fetching.md) | Talking to the API, errors, retries |
| 5 | [The field app](field-app.md) | The tablet: enrol, unlock, screens |
| 6 | [Offline sync](offline-sync.md) | The local database, signing, uploading |
| 7 | [UI and languages](ui-and-i18n.md) | Components, themes, translations, right to left |
| 8 | [Testing](testing.md) | Unit, component and browser tests |
| 9 | [Troubleshooting](troubleshooting.md) | It is broken. Where do I look? |

## The two apps are very different

| | Portal | Field app |
|---|---|---|
| Who | office people | operators, weighbridge, fuel |
| Needs network | yes | no |
| Signs in with | Keycloak | device key, then a PIN |
| Keeps data in | memory (TanStack Query) | IndexedDB (Dexie) |
| Routing | TanStack Router, many URLs | one screen at a time, no router |
| Installable | no | yes (PWA) |
