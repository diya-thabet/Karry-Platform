#!/usr/bin/env python3
"""Fuel data generator (Phase 3, P3.0): a month of tanks, deliveries, refuels and dips, with known anomalies and answers.

For each site: one fixed tank and one mobile bowser, each with a calibration table (dip cm → litres); a fleet of
machines of three types (loader, excavator, haul truck) with a tank capacity and a typical consumption in litres per
hour; every working day each machine works some hours and is refuelled every one or two days from one of the storages;
deliveries refill a storage when it runs low; every storage is dipped once a day.

Seeded anomalies (the ground truth `expected` lists what the rules must find, and only that):
- `overconsumption`        one machine burns 25 % more from the middle of the month (RULE-FUEL-05);
- `refuel_without_usage`   a refuel with no hours since the previous one (RULE-FUEL-06);
- `frequent_small_refuels` three small refuels of one machine in one shift (RULE-FUEL-08);
- `over_capacity`          a refuel above the machine's tank capacity + 5 % (RULE-FUEL-02);
- `tank_variance`          a day where 150 L are missing from the tank at the dip (RULE-FUEL-04);
- `delivery_variance`      a delivery whose dips show 1.5 % less than the delivery note (RULE-FUEL-01; the short
                           delivery also shows in that day's tank reconciliation, RULE-FUEL-04).

Each seeded entry lists the refuels (`dispense_ids`) and storage days it touches: they, and only they, may be flagged.

The golden answers (consumption intervals, baselines, anomalies, reconciliation per storage and day, delivery checks)
are computed by `fuel_oracle.py`, an independent plain computation, and written under `golden`.

Deterministic from the seed (same arguments → same bytes). Decimals as strings, units explicit.

Usage: generate_fuel.py [--seed 1] [--sites 1] [--machines 8] [--days 30] [--start 2026-11-02] [--out FILE]
"""
from __future__ import annotations

import argparse
import json
import random
import sys
import uuid
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta, timezone
from decimal import ROUND_HALF_EVEN, Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import fuel_oracle  # noqa: E402

TYPES = {  # litres per hour (typical), machine tank capacity in litres
    "loader": (Decimal("18"), Decimal("400")),
    "excavator": (Decimal("22"), Decimal("500")),
    "haul_truck": (Decimal("30"), Decimal("700")),
}
CENT = Decimal("0.01")
TENTH = Decimal("0.1")


class Generator:
    def __init__(self, seed: int) -> None:
        self.rng = random.Random(seed)

    def id(self) -> str:
        bits = self.rng.getrandbits(128) & ~(0xF << 76) & ~(0x3 << 62)
        return str(uuid.UUID(int=bits | (0x7 << 76) | (0x2 << 62)))

    def sha256(self) -> str:
        return f"sha256:{self.rng.getrandbits(256):064x}"

    def factor(self, spread: float) -> Decimal:
        return Decimal(str(round(self.rng.uniform(1 - spread, 1 + spread), 4)))


def calibration(capacity: Decimal, height_cm: int) -> list[tuple[Decimal, Decimal]]:
    """A horizontal cylinder's shape, approximated by 11 points: slow at the bottom and top, fast in the middle."""
    shape = [0, 0.052, 0.142, 0.252, 0.374, 0.5, 0.626, 0.748, 0.858, 0.948, 1]
    return [(Decimal(height_cm * index) / 10, (capacity * Decimal(str(share))).quantize(CENT)) for index, share in enumerate(shape)]


def dip_for(table: list[tuple[Decimal, Decimal]], litres: Decimal) -> Decimal:
    """The dip (to 0.1 cm) whose litres are closest to `litres`: the inverse of the table, as an attendant would read it."""
    for (cm_low, l_low), (cm_high, l_high) in zip(table, table[1:]):
        if l_low <= litres <= l_high:
            cm = cm_low + (litres - l_low) / (l_high - l_low) * (cm_high - cm_low)
            return cm.quantize(TENTH, rounding=ROUND_HALF_EVEN)
    return table[0][0] if litres < table[0][1] else table[-1][0]


def at(day: date, hour: int, minute: int = 0) -> str:
    return datetime.combine(day, time(hour, minute), tzinfo=timezone.utc).isoformat(timespec="seconds")


@dataclass(frozen=True)
class FuelPlan:
    """What to generate: the arguments of `generate`."""
    seed: int = 1
    sites: int = 1
    machines: int = 8
    days: int = 30
    start: date = date(2026, 11, 2)


@dataclass
class _Today:
    """A working day: its index in the month, its date, and the litres each storage gave out so far."""
    offset: int
    day: date
    dispensed: dict[str, Decimal]


@dataclass(frozen=True)
class _Fill:
    """One refuel: from which storage, into which machine, when, how much."""
    storage: dict
    asset: dict
    when: str
    litres: Decimal


class _FuelSite:
    """One site's month: a tank and a bowser, a fleet, and each day's work, refuels, seeded anomalies, deliveries and dips.

    Every random draw happens in the same order as before the split into steps, so a seed always gives the same bytes.
    """

    def __init__(self, g: Generator, data: dict, plan: FuelPlan, site_index: int) -> None:
        self.g, self.data, self.plan = g, data, plan
        self.site_id = g.id()
        data["sites"].append({"id": self.site_id, "code": f"S{site_index + 1:02d}"})
        self.tank = {"id": g.id(), "site_id": self.site_id, "kind": "fixed_tank", "product": "diesel",
                     "capacity_litres": "20000.00", "height_cm": 250}
        self.bowser = {"id": g.id(), "site_id": self.site_id, "kind": "mobile_bowser", "product": "diesel",
                       "capacity_litres": "4000.00", "height_cm": 120}
        self.stock: dict[str, Decimal] = {}
        for storage, opening in ((self.tank, Decimal("14000")), (self.bowser, Decimal("3000"))):
            self.open(storage, opening)
        self.tables = {storage["id"]: [(Decimal(cm), Decimal(litres)) for cm, litres in storage["calibration"]]
                       for storage in (self.tank, self.bowser)}
        self.assets = [self.machine(site_index, index) for index in range(plan.machines)]
        self.heavy = self.assets[0]  # the over-consuming machine
        days = plan.days
        self.seeded_days = {"refuel_without_usage": days // 3, "frequent_small_refuels": days // 4,
                            "over_capacity": days // 5, "tank_variance": days // 2 + 1, "delivery_variance": None}
        self.delivery_variance_done = False

    def open(self, storage: dict, opening: Decimal) -> None:
        """The storage's calibration table; the opening stock is what the table says for the opening dip, so the
        first day reconciles exactly."""
        table = calibration(Decimal(storage["capacity_litres"]), storage["height_cm"])
        storage["calibration"] = [[str(cm), str(litres)] for cm, litres in table]
        opening_dip = dip_for(table, opening)
        storage["opening_dip_cm"] = str(opening_dip)
        storage["opening_litres"] = str(fuel_oracle.litres_at(table, opening_dip).quantize(CENT))
        self.stock[storage["id"]] = fuel_oracle.litres_at(table, opening_dip)
        self.data["storages"].append(storage)

    def machine(self, site_index: int, index: int) -> dict:
        kind = list(TYPES)[index % len(TYPES)]
        rate, capacity = TYPES[kind]
        g = self.g
        return {"id": g.id(), "site_id": self.site_id, "code": f"{kind[:3].upper()}-{site_index + 1}{index + 1:02d}",
                "type": kind, "tank_capacity_litres": str(capacity), "meter_unit": "h",
                "meter": Decimal(str(g.rng.randint(2000, 9000))), "rate": rate * g.factor(0.08), "burnt": Decimal(0),
                "since_refuel": 0}

    def month(self) -> None:
        for offset in range(self.plan.days):
            today = _Today(offset, self.plan.start + timedelta(days=offset),
                           {self.tank["id"]: Decimal(0), self.bowser["id"]: Decimal(0)})
            for asset in self.assets:
                self.work(asset, today)
            self.seed_anomalies(today)
            for storage in (self.tank, self.bowser):
                self.evening(storage, today)

        self.data["seeded"].append({"kind": "overconsumption", "rule": "RULE-FUEL-05", "asset_id": self.heavy["id"],
                                    "from_day": (self.plan.start + timedelta(days=self.plan.days // 2)).isoformat()})
        for asset in self.assets:
            self.data["assets"].append({key: asset[key] for key in ("id", "site_id", "code", "type", "tank_capacity_litres", "meter_unit")})

    def work(self, asset: dict, today: _Today) -> None:
        """A day's hours; the machine is refuelled every second day or when it has burnt 60 % of its tank."""
        hours = Decimal(str(round(self.g.rng.uniform(6, 10), 1)))
        heavy_now = asset is self.heavy and today.offset >= self.plan.days // 2
        rate = asset["rate"] * (Decimal("1.25") if heavy_now else Decimal(1))
        asset["meter"] += hours
        asset["burnt"] += hours * rate * self.g.factor(0.05)
        asset["since_refuel"] += 1
        storage = self.bowser if asset["type"] != "haul_truck" else self.tank
        if self.due(asset):
            self.top_up(asset, storage, today, at(today.day, 15))

    @staticmethod
    def due(asset: dict) -> bool:
        return asset["since_refuel"] >= 2 or asset["burnt"] > Decimal(asset["tank_capacity_litres"]) * Decimal("0.6")

    def top_up(self, asset: dict, storage: dict, today: _Today, when: str) -> None:
        """What the machine burnt since its last refuel goes back in: it starts again from a full tank."""
        self.pour(today, _Fill(storage, asset, when, asset["burnt"].quantize(CENT)))
        asset["burnt"], asset["since_refuel"] = Decimal(0), 0

    def pour(self, today: _Today, fill: _Fill) -> dict:
        refuel = dispense(self.g, fill)
        self.data["dispenses"].append(refuel)
        today.dispensed[fill.storage["id"]] += fill.litres
        return refuel

    def seed_anomalies(self, today: _Today) -> None:
        """Each once, on machines other than the over-consuming one."""
        if today.offset == self.seeded_days["refuel_without_usage"]:
            self.refuel_without_usage(today)
        if today.offset == self.seeded_days["frequent_small_refuels"]:
            self.frequent_small_refuels(today)
        if today.offset == self.seeded_days["over_capacity"]:
            self.over_capacity(today)

    def refuel_without_usage(self, today: _Today) -> None:
        """A normal top-up at 17:00, then 40 L more at 18:00 with the meter unchanged."""
        other = self.assets[1]
        if other["burnt"] > 0:
            self.top_up(other, self.bowser, today, at(today.day, 17))
        extra = self.pour(today, _Fill(self.bowser, other, at(today.day, 18), Decimal("40.00")))
        self.data["seeded"].append({"kind": "refuel_without_usage", "rule": "RULE-FUEL-06", "asset_id": other["id"],
                                    "day": today.day.isoformat(), "dispense_ids": [extra["id"]]})

    def frequent_small_refuels(self, today: _Today) -> None:
        asset = self.assets[2]
        small_ids = []
        for minute in (0, 20, 40):
            asset["meter"] += Decimal("0.3")
            small_ids.append(self.pour(today, _Fill(self.bowser, asset, at(today.day, 19, minute), Decimal("12.00")))["id"])
        # The 36 L went into the machine: its next normal refuel tops up only what is left to burn.
        asset["burnt"] = max(Decimal(0), asset["burnt"] - Decimal("36.00"))
        self.data["seeded"].append({"kind": "frequent_small_refuels", "rule": "RULE-FUEL-08", "asset_id": asset["id"],
                                    "day": today.day.isoformat(), "dispense_ids": small_ids,
                                    "also": "RULE-FUEL-05 (12 L in 0.3 h is far above the machine's rate)"})

    def over_capacity(self, today: _Today) -> None:
        asset = self.assets[3]
        litres = (Decimal(asset["tank_capacity_litres"]) * Decimal("1.12")).quantize(CENT)
        asset["meter"] += Decimal("2.0")
        over = self.pour(today, _Fill(self.tank, asset, at(today.day, 20), litres))
        # Filled (and more): the machine starts again from a full tank.
        asset["burnt"], asset["since_refuel"] = Decimal(0), 0
        self.data["seeded"].append({"kind": "over_capacity", "rule": "RULE-FUEL-02", "asset_id": asset["id"],
                                    "day": today.day.isoformat(), "dispense_ids": [over["id"]],
                                    "also": "RULE-FUEL-05 (a tank's worth for 2 h of work)"})

    def evening(self, storage: dict, today: _Today) -> None:
        """The day's refuels leave the storage; a delivery refills it below 35 %; then the attendant dips it."""
        self.stock[storage["id"]] -= today.dispensed[storage["id"]]
        if self.stock[storage["id"]] < Decimal(storage["capacity_litres"]) * Decimal("0.35"):
            self.deliver(storage, today)
        if storage is self.tank and today.offset == self.seeded_days["tank_variance"]:
            self.stock[storage["id"]] -= Decimal("150.00")
            self.data["seeded"].append({"kind": "tank_variance", "rule": "RULE-FUEL-04", "storage_id": self.tank["id"],
                                        "day": today.day.isoformat()})
        table = self.tables[storage["id"]]
        dip_cm = dip_for(table, self.stock[storage["id"]])
        # The attendant reads the dip; from now on the stock is what the table says for that reading.
        self.stock[storage["id"]] = fuel_oracle.litres_at(table, dip_cm)
        self.data["dips"].append({"id": self.g.id(), "storage_id": storage["id"], "at": at(today.day, 21),
                                  "dip_cm": str(dip_cm), "photo": self.g.sha256()})

    def deliver(self, storage: dict, today: _Today) -> None:
        """Up to 85 % of capacity; the tank's first delivery is 1.5 % short at the dip (seeded)."""
        table = self.tables[storage["id"]]
        before_cm = dip_for(table, self.stock[storage["id"]])
        before = fuel_oracle.litres_at(table, before_cm)
        ordered = (Decimal(storage["capacity_litres"]) * Decimal("0.85") - before).quantize(Decimal("1"))
        received = self.received(storage, ordered, today)
        after_cm = dip_for(table, before + received)
        g = self.g
        self.data["deliveries"].append({"id": g.id(), "storage_id": storage["id"], "at": at(today.day, 17),
                                        "supplier": "Demo Fuels", "delivery_note": f"DN-{g.rng.randint(10000, 99999)}",
                                        "ordered_litres": str(ordered), "delivered_litres": str(ordered),
                                        "dip_before_cm": str(before_cm), "dip_after_cm": str(after_cm),
                                        "photos": [g.sha256(), g.sha256()]})
        self.stock[storage["id"]] = fuel_oracle.litres_at(table, after_cm) + (self.stock[storage["id"]] - before)

    def received(self, storage: dict, ordered: Decimal, today: _Today) -> Decimal:
        if storage is not self.tank or self.delivery_variance_done:
            return ordered
        self.delivery_variance_done = True
        self.data["seeded"].append({"kind": "delivery_variance", "rule": "RULE-FUEL-01", "storage_id": storage["id"],
                                    "day": today.day.isoformat(), "also": "RULE-FUEL-04 on that storage and day"})
        return (ordered * Decimal("0.985")).quantize(CENT)  # 1.5 % short at the dip


def generate(*, seed: int = 1, sites: int = 1, machines: int = 8, days: int = 30, start: date = date(2026, 11, 2)) -> dict:
    plan = FuelPlan(seed, sites, machines, days, start)
    if machines < 4:
        raise ValueError("machines are at least 4: the seeded anomalies use the first four")
    g = Generator(seed)
    data: dict = {"seed": seed, "start": start.isoformat(), "days": days, "sites": [], "storages": [], "assets": [],
                  "deliveries": [], "dispenses": [], "dips": [], "seeded": []}
    for site_index in range(sites):
        _FuelSite(g, data, plan, site_index).month()

    data["golden"] = {**fuel_oracle.consumption(data), **fuel_oracle.reconciliation(data)}
    return data


def dispense(g: Generator, fill: _Fill) -> dict:
    return {"id": g.id(), "storage_id": fill.storage["id"], "asset_id": fill.asset["id"], "at": fill.when,
            "litres": str(fill.litres), "meter": str(fill.asset["meter"].quantize(TENTH)), "meter_unit": "h",
            "meter_photo": g.sha256(), "totalizer_photos": [g.sha256(), g.sha256()]}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--sites", type=int, default=1)
    parser.add_argument("--machines", type=int, default=8)
    parser.add_argument("--days", type=int, default=30)
    parser.add_argument("--start", type=date.fromisoformat, default=date(2026, 11, 2))
    parser.add_argument("--out", type=Path, help="write here instead of standard output")
    args = parser.parse_args(argv)
    text = json.dumps(generate(seed=args.seed, sites=args.sites, machines=args.machines, days=args.days, start=args.start),
                      indent=2, ensure_ascii=False, default=str) + "\n"
    if args.out:
        args.out.write_text(text, encoding="utf-8", newline="\n")
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
