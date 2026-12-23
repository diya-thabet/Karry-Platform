---
title: "ADR-0056: Inventory and warehouses"
area: adr
tags: [adr, phase-5, inventory, warehouses, stock, transfers]
source: "Phase 5 plan §12.4 and §12.5"
status: proposed
last_updated: 2026-12-17
---

# ADR-0056: Inventory and warehouses

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 5 sub-phases](../04-phases/phase-05-inventory-warehouses/sub-phases.md)

- **Status:** Proposed (2026-12-17, P5.1)

## Context

Phase 5 keeps the spare parts and materials of the company's stores, and every movement between them, so that nothing
leaves without a name on it. Later sub-phases (ledger, issues, transfers, counts) build on the choices here.

## Decision

1. **One module, `Inventory`**, with its own schema, forced row security and events in the ledger in the same
   transaction. It reads other modules only through their contracts.
2. **Every store stands on a site.** A central store is a store of kind `central`, on any site; a company whose central
   store is not on a quarry creates a site of type `warehouse-only` for it. Permissions then work with the site scope
   that exists: a person with a role on the site covers its stores. No per-store role assignment is added.
3. **Kinds are `central`, `site` and `workshop`.** Fuel is not a kind: fuel stays in the Fuel module's ledger, and
   there is never a second one. The "in transit", "quarantine" and "scrap" stores are made by the system, not edited
   by people, and arrive with the movements that need them (P5.3, P5.5).
   *Changed for quarantine by ADR-0058 §7 (P5.3): it is a fourth kind, `quarantine`, that a person adds like another
   store, because it stands on a site and has its own name, bins and keepers.*
4. **Plans.** `inventory` (every plan) allows one store on each site, of kind `site` or `workshop`.
   `inventory.multi-store` (Professional and up) allows more than one, and the `central` kind; transfers and counts
   will need it too. After a downgrade the extra stores stay and can be read and used; no new one is added.
5. **One item name**, in the company's language, as for parts and checklists. An item has a code unique in the
   company, a category, a base unit, how it is tracked (`none`, `lot`, `serial`), a criticality (A, B, C) and
   part numbers.
6. **Quantities are decimals with an explicit unit**, three decimal places at most. Base units are the shared kernel's:
   pieces, litres, kilograms, tonnes. A pack ("box = 12") is the item's own factor to its base unit, not a new unit.
7. **Money is decimal in the company's currency**; the weighted average cost keeps four decimals.
8. **People are named by user id**, never by sign-in subject: a storekeeper may have only a tablet PIN. Who is
   responsible for a store, from which day to which, is Inventory's own data, apart from role assignments.
   A duty runs over days, both included. Several people may keep a store at once; one person's duties on a store do
   not overlap. A duty is ended, never deleted. Naming a keeper grants no permission.
9. **The link to the maintenance catalogue points one way**, from an item to a wear part, and comes with issues to
   work orders (P5.3) through a Maintenance contract. A linked item shows the wear part's part numbers.
10. **The store tablet is a device role, `store`**, added with offline issues (P5.4) as `weighbridge` was
    ([ADR-0045](0045-weighbridge-desk.md)).

11. **Item labels (P5.1 slice 5).** An item's QR label carries `KRI1:` and the item's identifier. Not its code, which can be changed and would leave printed
labels stale. Not a random token that can be reissued, as machines have (ADR-0026): an item's label is printed on many
bins and packs, so replacing it would void them all. The prefix keeps the field app from reading an item as a machine
(`KRY1:`). The identifier is not a secret: another company's gets the same "not found" as an unknown one.
Sheets are the machines' A4 3 × 8 sheets, drawn by shared code in `Karry.BuildingBlocks/Labels`. The standard PDF
fonts have Latin letters only, so a name in Arabic or N'Ko prints as question marks (C-43); the code and QR are unaffected.

## Consequences

A central store needs a site, which is one more thing to set up for a company with a head-office store. A company that
wants a storekeeper limited to one store of a site cannot have it until a store scope is added. Lengths (belts, hoses)
are counted in pieces until a metre unit is added.
