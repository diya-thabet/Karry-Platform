---
title: "ADR-0055: Maintenance"
area: adr
tags: [adr, phase-4, maintenance, rul, work-orders, sync]
source: "Phase 4 plan §11.4 and §11.5; computational engines §10.5"
status: proposed
last_updated: 2026-12-14
---

# ADR-0055: Maintenance

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 4 sub-phases](../04-phases/phase-04-maintenance/sub-phases.md)

- **Status:** Proposed (2026-12-14, P4.0)

## Context

Phase 4 predicts when wear parts end, warns early enough to order them, and records the workshop's work, offline.

## Decision

1. **One module, `Maintenance`**, with its own schema, forced row security and events in the ledger in the same
   transaction. It reads other modules only through their contracts (assets and meters, verified shift entries, site
   calendar) and reacts to their events.
2. **Remaining life is a pure function in the domain**: inputs in, result and its inputs out, with a formula version.
   It follows [engines §10.5](../03-domain/computational-engines.md#105-hybrid-maintenance--rul-engine). What is
   stored is a read model that can be rebuilt. Every figure carries its unit (hours, km, days, tonnes), and one that
   rests on an estimate says so.
3. **Tonnage is left out until there is data.** No module measures tonnes through a part before Phase 6; a part rated
   only in tonnes shows no estimate and says why, rather than a guess.
4. **Recomputed** when a verified shift entry or a meter event touches the machine, and each night for all. Both are
   idempotent: an alert exists once per installed part and cycle.
5. **Lives and lead times are data**, seeded with drafted values that are marked as drafts until a planner confirms
   them.
6. **The mechanic's work is signed on the tablet** as sync commands, like a shift start and end; records are never
   edited, a correction is a new version.
7. **Money** (labour rate, parts, external cost) is decimal in the company's currency and masked by role.

## Consequences

Parts rated only in tonnes are not predicted until Phase 6. The estimates are only as good as the lives entered: the
screens show the inputs of every figure so a planner can challenge them.
