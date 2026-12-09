---
title: "ADR-0046: Fuel storages and stock"
area: adr
tags: [adr, phase-3, p3-8, fuel, tanks, calibration, reconciliation]
source: "Phase 3 sub-phase plan (sub-phases.md, P3.8), US-P3-FUEL-01, US-P3-FUEL-04"
status: accepted
last_updated: 2026-11-27
---

# ADR-0046: Fuel storages and stock

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 3 sub-phases](../04-phases/phase-03-weighbridge-fuel-pilot/sub-phases.md)

- **Status:** Accepted (proposed 2026-11-27 in P3.0; accepted 2026-12-08, P3.8 slice 1)
- **Date:** 2026-11-27

## Context

Fuel is the largest controllable cost of a quarry and the easiest to steal. Stock is measured by dipping tanks;
dips are converted to litres through each tank's calibration table. A dipstick reads to 0.1 cm.

## Decision

### 1. Storages and calibration

A storage is a fixed tank or a mobile bowser (product, capacity, site, dispenser meter). Its calibration table (dip cm →
litres) is versioned; it must be strictly increasing; litres between points by linear interpolation; a dip outside the
table is refused. Volumes in litres as `decimal(12,2)`; temperature recorded, not corrected, in P3.

### 2. Stock is derived

Stock is never stored: opening + deliveries − dispenses (− transfers) is compared with dips. Litres read from a dip are
rounded to 0.01 L **at the reading** (as a person writes them down); every figure after is exact on those values, so a
reconciliation's figures add up to the digit.

### 3. Reconciliation and its tolerance

Per storage and period (a day by default): variance = opening + delivered − dispensed − closing; variance % of the
period's dispensed volume (of the opening when nothing was dispensed). **RULE-FUEL-04 fires when |variance| is larger
than both 0.5 % (tenant setting) of that base and the dip uncertainty** (what one 0.1 cm step is worth in litres at the
opening and at the closing level, added). A loss smaller than the dipstick can measure cannot be told from a reading
error; flagging it would raise false alerts on quiet days. Found with the P3.0 golden data: a fixed 0.5 % flagged
dipstick noise on light days.

As built (P3.8 slice 1): `CalibrationTable` (Fuel domain) takes 2 to 2000 points, dips in 0.1 cm steps and litres to
0.01 L, both strictly increasing; a reading rounds half to even, as the golden month's oracle does, and the table's
first and last dips are in range.

As built (P3.8 slice 2a): a storage keeps its site, code, kind and product for good (its stock history is of that
product on that site); name, capacity and meter change. `fuel.storages.read` and `fuel.storages.manage` are site-scoped;
manage is held by the tenant admin and the site manager, and needs no second factor. A storage is archived, never
deleted.

As built (P3.8 slice 2b): calibration versions are their own append-only table (`fuel.calibrations`, trigger and revoked
grants). A storage's first version may start on any day; a later one starts on the site's today or after, so no past day
is read differently; of two starting the same day the newer wins. Adding one is `fuel.calibrations.manage`: privileged,
tenant admin only. The CSV is two columns (dip cm, litres); with `;` or tabs a decimal comma and thousands spaces are
read, with commas the numbers use a dot; a value that is too precise is refused, never rounded. The table's top is not
checked against the storage's capacity.

As built (P3.8 slice 3): the "signature" of the opening stock (US-P3-FUEL-01 AC2) is the portal's, as for a reversal's
countersignature (ADR-0051 §2): a declaration after a recent sign-in, ledgered under the person's name; office users
hold no signing key. `fuel.stock.open` (tenant admin, site manager, storekeeper). The litres come from the dip and the
table in force on the day measured, never typed. Append-only (`fuel.opening_stocks`): a correction is a new one with a
reason of 10 to 500 characters, and the last one counts.

As built (P3.9 slice 1): `fuel.dip.record.v1` carries a signed `fuel.dip` record `{dipId, storageId, dipMm, at, photo}`.
The tablet never sends litres: the server reads them from the table in force on the site's day of the reading and stores
them with the table's number (`fuel.dips`, append-only, with the signer, device, envelope and record hash). A signed
fact is never refused for a business reason: no table in force (`NO_CALIBRATION`), a dip outside the table
(`DIP_OUT_OF_RANGE`), a storage on another site than the tablet's (`STORAGE_NOT_ON_SITE`) and a signer no longer allowed
on the site (`SIGNER_NOT_ALLOWED`) are stored with those flags and returned as a conflict. Refused for good: a record of
the wrong shape (extra members such as litres, a dip over 20 000 mm, a bad photo hash), an envelope bound to another
record, an unknown storage, an ID reused with another envelope. The same command again is accepted without a new row.

As built (P3.9 slice 2): the tablet pulls two collections, `fuelStorages` (the site's active tanks and bowsers: id, code,
kind, product, name, capacity) and `fuelCalibrations` (id, storage, number, effective-from date, points as string pairs).
An archived or moved storage, and its tables, come as removes. Tables never change, so they ride with their storage's
first appearance or when added. The tablet shows litres at once; the server stays the reader of record.

As built (P3.9 slice 3): `fuel.delivery.record.v1` carries a signed `fuel.delivery` record: supplier, note number, ordered
and delivered litres (to 0.01 L, at most 1 000 000), the dips before and after in whole mm, an optional temperature
(−30 to 80 °C), the time, and the photos of the note and (optionally) the supplier's meter. The server reads both dips
with the one table in force when it was made and stores each, the difference as `measured_litres` (what really went in),
and the note's `delivered_litres` as the supplier's claim; RULE-FUEL-01 (the variance and its tolerance) is P3.10's, computed
from these columns. Flags as for a dip, plus `DELIVERY_NOT_MEASURABLE` when either dip could not be read. Append-only
`fuel.deliveries`; the portal lists them at `GET /fuel/storages/{id}/deliveries`.

As built (P3.9 slice 4): a machine's own fuel tank capacity lives on the asset, not in Fuel (`assets.assets.fuel_tank_litres`,
numeric(7,1), null = unknown): `PUT /assets/{id}/fuel-tank {capacityLitres}` (more than 0, at most 10 000 L, to 0.1 L; null
clears; asset registry permission; a disposed asset keeps its tank), ledgered as `assets.asset_fuel_tank_changed.v1`, shown
as `fuelTankLitres` on the asset and in the tablet's asset row. The refuel's rule (RULE-FUEL-02) reads it. A portal control
to set it comes with the tablet slice.

As built (P3.9 slice 6): `fuel.dispense.record.v1` carries a `fuel.dispense` record signed by the attendant and, in
`coSignature`, by the receiver (ADR-0052): storage, machine, litres (more than 0, at most 50 000, to 0.01 L), the
dispenser's totalizer before and after with their photos, the machine's meter (both or neither) with an optional photo.
Stored with flags, never refused: `LITRES_OVER_TANK` (RULE-FUEL-02: more than 105 % of the machine's tank when known),
`ASSET_UNKNOWN`, `ASSET_NOT_ON_SITE`, `RECEIVER_NOT_ALLOWED`, `RECEIVER_IS_ATTENDANT`, plus the storage and signer flags of a dip. The
tolerance is a constant (`DispenseRules.TankTolerance`) until P3.10 makes it a setting. The meter against the shift
entries (RULE-FUEL-03) is P3.10's. Append-only `fuel.dispenses`; the portal lists them at `GET /fuel/storages/{id}/dispenses`.

As built (P3.9 slice 7): `fuel.other_use.record.v1` (underscore: the upload accepts letters, digits, dots and underscores in a command type) carries a `fuel.other_use` record signed by the attendant: storage, kind
(`generator`, `external-vehicle`, `sale`), who it went to (at most 100 characters), litres (at most 50 000), a reason of 10 to
500 characters, the totalizer before and after with their photos. Stored with the storage and signer flags; pending until
decided. **The approval is Fuel's own, not the review queue:** the queue (ADR-0037) corrects versioned records and asks their
module for `IReviewableRecords`; an other use has no versions to correct, only a yes or a no. `POST /fuel/other-uses/{id}/decision
{decision: approve|decline, note}` needs `fuel.other-use.approve` (site scope: tenant admin, site manager), a recent sign-in and an
idempotency key; a decline needs a note of 10 to 500 characters; it is made once (`fuel.other_use_decided`, 409), by a person other
than the one who gave the fuel out (the caller's linked field account, as for a reversal: `fuel.approver_is_signer`, 403), and is
ledgered (`fuel.other_use_decided.v1`) with the other use. Both tables are append-only (`fuel.other_uses`, `fuel.other_use_decisions`).
The litres leave the stock whether or not the use is approved; the decision is oversight, shown in the portal at
`GET /fuel/storages/{id}/other-uses` and flagged to a controller by P3.10.

## Consequences

- Reconciliations are reproducible from the stored readings; the golden month (`tests/vectors/fuel-golden-month.json`)
  is the reference (TC-P3-FUEL-002).
- Small, slow losses below the dip uncertainty show only over longer periods (weekly and monthly views).

## Alternatives considered

| Option | Why not |
|---|---|
| Fixed % tolerance only | False alerts on low-throughput days (P3.0 data) |
| Store a running stock | A wrong reading would propagate; derived stock re-computes cleanly on late data |

As built (P3.10 slice 2): `GET /fuel/storages/{id}/reconciliation?from=&to=` (site days, at most 31; `fuel.storages.read`) reconciles between the last measure (a dip read in litres, or a declared opening stock, counted from the start of its day) before the period and the last measure in it; deliveries, refuels and other uses (whatever the decision) between the two measures are counted. The dip uncertainty is the step of one 0.1 cm at each measure with the table in force that day. The tolerance is RULE-FUEL-04's `varianceTolerancePercent` (0.1 to 10, default 0.5). Nothing is stored: a late dip changes the next read.
