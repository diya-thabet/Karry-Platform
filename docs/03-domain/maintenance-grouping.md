---
title: "Maintenance grouping (grp-1)"
status: approved
audience: [developers, experts]
last_updated: 2026-12-16
---

# Grouped stops, `grp-1`

Which work on a machine can share one stop (US-P4-MNT-14).

## The rule

- An **item** is a plan task or a fitted part with the days left until it is due. An overdue item is due today.
- Items are taken soonest first. A **stop** is placed on the due day of the first item not yet placed, and takes every
  item due at most *tolerance* days later (5 by default, 0 to 30). Then the next stop.
- So no item is done after it is due, none earlier than the tolerance, and the number of stops is the smallest possible.
- A stop of one item is an ordinary due item; the screen proposes the stops of two or more.

## What a proposal says

| Figure | Definition |
|---|---|
| Days early | the item's due day minus the stop's day |
| Life given up (%) | days early / the item's whole life in days, at most 100; unknown without that life |
| Stops saved | items on the stop minus one |
| Work | the sum of the known durations, with the count of items of unknown duration |

Example: tasks or parts due in 10, 12 and 14 days give one stop in 10 days, two stops saved; the second is done 2 days
early.
