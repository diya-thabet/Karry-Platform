---
title: "Frontend: the field app"
area: architecture
tags: [tutorial, frontend, field, pwa, tablet, pin, weighbridge]
source: "apps/field/src"
status: draft
last_updated: 2026-12-11
---

# The field app

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

Folder: `src/frontend/apps/field/src/`. It is a **PWA**: after the first load it works with no network.

## The three states of a tablet

```mermaid
stateDiagram-v2
    [*] --> NotEnrolled
    NotEnrolled --> Locked: enrolled with a code
    Locked --> Unlocked: employee ID and PIN
    Unlocked --> Locked: lock button or no touch for a while
    Unlocked --> FieldHome: role field
    Unlocked --> DeskHome: role weighbridge
```

## Unlock rules

| Situation | Result |
|---|---|
| online | the server checks the PIN |
| offline | the tablet checks it, if this user unlocked online here within the allowed window |
| 5 wrong PINs | locked for 5 minutes |
| 10 wrong PINs | only an online unlock works |

## Screens

The app has **no router**. A piece of state chooses the screen.

```mermaid
flowchart TD
    home["Field home"] --> st["StartShift: checklist, meter, signature"]
    home --> en["EndShift"]
    home --> hi["History"]
    home --> fu["FuelHub: dip, delivery, dispense, other use"]
    home --> mf["MachineFinder: QR or typed code"]
    desk["Desk home"] --> p1["PassOne"]
    desk --> p2["PassTwo"]
    desk --> tk["TicketSigning, TicketPrint"]
    desk --> rv["TicketReversal"]
    desk --> dc["DayClose"]
```

## Where the logic is

Screens (`.tsx`) are kept thin. Rules are plain TypeScript files that are easy to test.

| File | Holds |
|---|---|
| `startRules.ts`, `endRules.ts`, `shiftRules.ts` | shift entry checks |
| `activeShift.ts` | the shift the operator is running |
| `shifts.ts`, `zoneClock.ts`, `isoTime.ts` | the site's shift calendar and its local time |
| `checklistRules.ts` | checklist answers |
| `refuelRules.ts`, `fuelStock.ts` | fuel |
| `passOneRules.ts`, `passTwoRules.ts` | weighing |
| `numberingRules.ts`, `priceRules.ts` | ticket numbers and prices |
| `signShiftEntry.ts`, `signTicket.ts`, `signFuel.ts` | building signed commands |
| `tablet.ts` | enrolment |
| `unlock.ts`, `autoLock.ts` | PIN and locking |
| `sync.ts`, `uploads.ts` | download and upload |
| `drafts.ts` | forms started and not yet signed |

`main.tsx` builds a `FieldEnvironment` (database, camera, scanner, position, push...). Tests give fakes instead, so they need no real camera.

> The files are named by what they do. Be careful with names that differ only in capital letters: on Windows `ReverseTicket.tsx` and `reverseTicket.ts` can be confused.

## Updates

A new version downloads in the background. The home screen **offers** it; it never installs while someone is filling a form.

## Rules you must never break

- **Offline never loses data.** Save to IndexedDB before showing "done".
- A signed record is **never edited**.
- Photos have their hidden location data removed and are at most 1 MB each.
- The private key stays in the browser and cannot be exported.
