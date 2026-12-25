#!/usr/bin/env python3
"""Weighbridge data generator (Phase 3, P3.0): trucks, customers, products and days of two-pass scale tickets.

Each site has a fleet of trucks (plate, hauler, registered tare, legal payload), customers (one blocked), products, and
operating hours 06:00–18:00. Every working day, trucks come in empty (first pass: tare), load, and leave (second pass:
gross); weights are in kilograms, rounded to the scale's 20 kg division; the net is gross − tare; each pass carries an
indicator photo (manual entry, P3: no indicator link). A truck needs at least 40 minutes between two outbound tickets.

Seeded anomalies, once each per site (the ground truth `seeded` lists the ticket each must flag, and only that one):
- `tare_deviation`        the first pass weighs the truck 6 % above its registered tare (RULE-WB-01, > 3 %);
- `overload`              the net is above the truck's legal payload (RULE-WB-02);
- `impossible_turnaround` the same truck leaves loaded 8 minutes after its previous ticket (RULE-WB-03, < 20 min);
- `after_hours`           a ticket at 19:30, outside the site's hours (RULE-WB-04);
- `missing_photo`         a manual weight without an indicator photo (RULE-WB-05);
- `blocked_customer`      a ticket for the blocked customer, issued with an override (RULE-WB-07).
One ticket is reversed (with a reason) and re-issued: no rule fires for a single reversal (RULE-WB-06 is a rate over time).

`golden` holds what `rules()` (a plain, independent implementation of RULE-WB-01 … 05 and 07) flags; the tests check it
equals the seeded ground truth.

Deterministic from the seed. Decimals as strings, units explicit (kg, t).

Usage: generate_weighbridge.py [--seed 1] [--sites 1] [--trucks 20] [--days 5] [--start 2026-11-02] [--out FILE]
"""
from __future__ import annotations

import argparse
import json
import random
import sys
import uuid
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta, timezone
from decimal import Decimal
from pathlib import Path

DIVISION_KG = 20
OPEN, CLOSE = time(6), time(18)
MIN_TURNAROUND = timedelta(minutes=20)  # RULE-WB-03 (tenant setting, catalogue default)
TARE_DEVIATION = Decimal("0.03")  # RULE-WB-01
ANOMALIES = ("tare_deviation", "overload", "impossible_turnaround", "after_hours", "missing_photo", "blocked_customer")
PRODUCTS = (("GR-0-31.5", "Gravel 0/31.5"), ("GR-6-10", "Gravel 6/10"), ("SA-0-4", "Sand 0/4"), ("BL-500", "Rip-rap 300/500"))


class Generator:
    def __init__(self, seed: int) -> None:
        self.rng = random.Random(seed)

    def id(self) -> str:
        bits = self.rng.getrandbits(128) & ~(0xF << 76) & ~(0x3 << 62)
        return str(uuid.UUID(int=bits | (0x7 << 76) | (0x2 << 62)))

    def sha256(self) -> str:
        return f"sha256:{self.rng.getrandbits(256):064x}"

    def kg(self, low: int, high: int) -> int:
        return self.rng.randint(low // DIVISION_KG, high // DIVISION_KG) * DIVISION_KG

    def plate(self) -> str:
        letters = "ABCDEFGHJKLMNPRSTVWXYZ"
        return f"{self.rng.choice(letters)}{self.rng.choice(letters)}-{self.rng.randint(100, 999)}-{self.rng.choice(letters)}{self.rng.choice(letters)}"


def stamp(day: date, minutes: int) -> datetime:
    return datetime.combine(day, time(0), tzinfo=timezone.utc) + timedelta(minutes=minutes)


def tonnes(kg: int) -> str:
    return str((Decimal(kg) / 1000).quantize(Decimal("0.001")))


@dataclass(frozen=True)
class _Sale:
    """Who carries what for whom."""
    truck: dict
    customer: dict
    product: dict


@dataclass(frozen=True)
class _Passes:
    """The two passes over the scale: when, and what the scale read."""
    first_at: datetime
    second_at: datetime
    first_kg: int
    second_kg: int


class _WeighSite:
    """One site: its trucks, customers and products, its days of tickets, then its seeded anomalies and a reversal."""

    def __init__(self, g: Generator, data: dict, site_index: int, trucks: int) -> None:
        self.g, self.data = g, data
        self.site_id = g.id()
        data["sites"].append({"id": self.site_id, "code": f"S{site_index + 1:02d}", "opens": OPEN.isoformat(),
                              "closes": CLOSE.isoformat(), "ticket_prefix": f"S{site_index + 1:02d}-"})
        self.fleet = [self.truck() for _ in range(trucks)]
        self.customers = [{"id": g.id(), "site_ids": [self.site_id], "legal_name": f"Demo Client {index + 1:02d}",
                           "tax_id": f"TX{g.rng.randint(100000, 999999)}", "status": "active",
                           "basis": "t" if index % 3 else "m3_loose"} for index in range(10)]
        self.customers[-1]["status"] = "blocked"
        self.customers[-1]["blocked_reason"] = "Unpaid invoices"
        self.products = [{"id": g.id(), "code": code, "name": name, "unit": "t"} for code, name in PRODUCTS]
        data["trucks"] += self.fleet
        data["customers"] += self.customers
        data["products"] += self.products
        self.active = [customer for customer in self.customers if customer["status"] == "active"]
        self.number = 0

    def truck(self) -> dict:
        g = self.g
        return {"id": g.id(), "site_id": self.site_id, "plate": g.plate(), "hauler_id": g.rng.choice(self.data["haulers"])["id"],
                "registered_tare_kg": g.kg(9000, 16000), "max_payload_kg": g.kg(20000, 32000), "axles": g.rng.choice((3, 4, 5))}

    def sale(self, truck: dict) -> _Sale:
        """An active customer, then a product, drawn in that order."""
        return _Sale(truck, self.g.rng.choice(self.active), self.g.rng.choice(self.products))

    def issue(self, sale: _Sale, passes: _Passes) -> dict:
        self.number += 1
        item = ticket(self.g, {"site_id": self.site_id, "number": self.number}, sale, passes)
        self.data["tickets"].append(item)
        return item

    def day(self, day: date) -> None:
        """Each truck's trips from its first arrival until closing; a truck needs 45 to 120 minutes between trips."""
        next_free = {truck["id"]: 6 * 60 + self.g.rng.randint(0, 90) for truck in self.fleet}
        for truck in self.fleet:
            while next_free[truck["id"]] + 30 < 18 * 60:
                next_free[truck["id"]] = self.trip(truck, day, next_free[truck["id"]])

    def trip(self, truck: dict, day: date, first_at: int) -> int:
        """One ticket from `first_at` (minutes from midnight); returns when the truck is free again."""
        g = self.g
        second_at = first_at + g.rng.randint(15, 30)
        tare = truck["registered_tare_kg"] + g.kg(-200, 200)
        net = g.kg(int(truck["max_payload_kg"] * 0.6), int(truck["max_payload_kg"] * 0.97))
        self.issue(self.sale(truck), _Passes(stamp(day, first_at), stamp(day, second_at), tare, tare + net))
        return second_at + g.rng.randint(45, 120)

    def seed(self, last: date) -> None:
        """The anomalies, once each, on tickets of this site; then a reversal (wrong product)."""
        site_tickets = [item for item in self.data["tickets"] if item["site_id"] == self.site_id]
        self.tare_deviation(site_tickets[3])
        self.overload(site_tickets[7])
        self.impossible_turnaround(site_tickets[11])
        self.after_hours(last)
        site_tickets[15]["second_pass"]["photo"] = None
        self.seeded("missing_photo", site_tickets[15])
        self.blocked_customer(site_tickets[19])
        original = site_tickets[23]
        self.data["reversals"].append({"id": self.g.id(), "site_id": self.site_id, "original_ticket_id": original["id"],
                                       "reason": "Wrong product", "weighmaster_signed": True,
                                       "controller_countersigned": True, "at": original["second_pass"]["at"]})

    def seeded(self, kind: str, item: dict) -> None:
        self.data["seeded"].append({"kind": kind, "site_id": self.site_id, "ticket_id": item["id"]})

    def truck_of(self, item: dict) -> dict:
        return next(t for t in self.fleet if t["id"] == item["truck_id"])

    def tare_deviation(self, victim: dict) -> None:
        """The first pass 6 % above the registered tare."""
        heavier = round(self.truck_of(victim)["registered_tare_kg"] * 1.06 / DIVISION_KG) * DIVISION_KG
        set_weights(victim, heavier, heavier + victim["net_kg"])
        self.seeded("tare_deviation", victim)

    def overload(self, victim: dict) -> None:
        """The net 8 % above the legal payload."""
        over = round(self.truck_of(victim)["max_payload_kg"] * 1.08 / DIVISION_KG) * DIVISION_KG
        set_weights(victim, victim["first_pass"]["weight_kg"], victim["first_pass"]["weight_kg"] + over)
        self.seeded("overload", victim)

    def impossible_turnaround(self, base: dict) -> None:
        """A second outbound ticket 8 minutes after the truck's previous one."""
        leave = datetime.fromisoformat(base["second_pass"]["at"])
        sale = self.sale(self.truck_of(base))
        empty = base["first_pass"]["weight_kg"]
        quick = self.issue(sale, _Passes(leave + timedelta(minutes=2), leave + timedelta(minutes=8), empty, empty + self.g.kg(15000, 18000)))
        self.seeded("impossible_turnaround", quick)

    def after_hours(self, last: date) -> None:
        """19:30 on the last day."""
        truck = self.fleet[0]
        sale = self.sale(truck)
        empty = truck["registered_tare_kg"]
        late = self.issue(sale, _Passes(stamp(last, 19 * 60 + 15), stamp(last, 19 * 60 + 30), empty, empty + self.g.kg(15000, 18000)))
        self.seeded("after_hours", late)

    def blocked_customer(self, victim: dict) -> None:
        """The blocked customer, with the site manager's override."""
        victim["customer_id"] = self.customers[-1]["id"]
        victim["override"] = {"by": "site_manager", "reason": "Cash payment on site"}
        self.seeded("blocked_customer", victim)


@dataclass(frozen=True)
class WeighPlan:
    """What to generate: the arguments of `generate`."""
    seed: int = 1
    sites: int = 1
    trucks: int = 20
    days: int = 5
    start: date = date(2026, 11, 2)


def generate(**options) -> dict:
    """The data of a WeighPlan, whose fields are the options."""
    plan = WeighPlan(**options)
    g = Generator(plan.seed)
    data: dict = {"seed": plan.seed, "start": plan.start.isoformat(), "days": plan.days, "sites": [], "haulers": [], "trucks": [], "customers": [],
                  "products": [], "tickets": [], "reversals": [], "seeded": []}
    data["haulers"] = [{"id": g.id(), "name": name} for name in ("Transports Demo A", "Demo Haulage", "Camions du Nord", "Logistique Sud")]
    for site_index in range(plan.sites):
        site = _WeighSite(g, data, site_index, plan.trucks)
        for offset in range(plan.days):
            site.day(plan.start + timedelta(days=offset))
        site.seed(plan.start + timedelta(days=plan.days - 1))

    data["golden"] = rules(data)
    return data


def ticket(g: Generator, place: dict, sale: _Sale, passes: _Passes) -> dict:
    """A ticket; `place` is its site and its number there."""
    item = {"id": g.id(), **place, "direction": "outbound", "truck_id": sale.truck["id"],
            "driver": f"Driver {g.rng.randint(1, 60):02d}", "customer_id": sale.customer["id"], "product_id": sale.product["id"],
            "first_pass": {"at": passes.first_at.isoformat(timespec="seconds"), "weight_kg": passes.first_kg, "source": "MANUAL",
                           "photo": g.sha256()},
            "second_pass": {"at": passes.second_at.isoformat(timespec="seconds"), "weight_kg": passes.second_kg, "source": "MANUAL",
                            "photo": g.sha256()}}
    set_weights(item, passes.first_kg, passes.second_kg)
    return item


def set_weights(item: dict, tare_kg: int, gross_kg: int) -> None:
    item["first_pass"]["weight_kg"] = tare_kg
    item["second_pass"]["weight_kg"] = gross_kg
    item["net_kg"] = gross_kg - tare_kg
    item["net_t"] = tonnes(gross_kg - tare_kg)


def tare_deviates(item: dict, truck: dict) -> bool:
    """RULE-WB-01: the first pass more than 3 % away from the registered tare."""
    tare, registered = Decimal(item["first_pass"]["weight_kg"]), Decimal(truck["registered_tare_kg"])
    return abs(tare - registered) / registered > TARE_DEVIATION


def too_quick(before: datetime | None, leave: datetime) -> bool:
    """RULE-WB-03: the truck left loaded less than the minimum turnaround after its previous ticket."""
    return before is not None and leave - before < MIN_TURNAROUND


def outside_hours(site: dict, leave: datetime) -> bool:
    """RULE-WB-04: the ticket closed outside the site's opening hours."""
    return not time.fromisoformat(site["opens"]) <= leave.time() <= time.fromisoformat(site["closes"])


def photo_missing(item: dict) -> bool:
    """RULE-WB-05: a manual weight without its indicator photo."""
    return item["first_pass"]["photo"] is None or item["second_pass"]["photo"] is None


def rules(data: dict) -> dict:
    """RULE-WB-01 … 05 and 07, written plainly: the reference the Weighbridge module's rules are checked against."""
    trucks = {truck["id"]: truck for truck in data["trucks"]}
    customers = {customer["id"]: customer for customer in data["customers"]}
    sites = {site["id"]: site for site in data["sites"]}
    flags: list[dict] = []
    previous_leave: dict[str, datetime] = {}
    for item in sorted(data["tickets"], key=lambda entry: entry["second_pass"]["at"]):
        truck = trucks[item["truck_id"]]
        leave = datetime.fromisoformat(item["second_pass"]["at"])
        checks = (
            ("RULE-WB-01", tare_deviates(item, truck)),
            ("RULE-WB-02", item["net_kg"] > truck["max_payload_kg"]),
            ("RULE-WB-03", too_quick(previous_leave.get(truck["id"]), leave)),
            ("RULE-WB-04", outside_hours(sites[item["site_id"]], leave)),
            ("RULE-WB-05", photo_missing(item)),
            ("RULE-WB-07", customers[item["customer_id"]]["status"] == "blocked"),
        )
        previous_leave[truck["id"]] = leave
        flags += [{"rule": rule, "ticket_id": item["id"]} for rule, hit in checks if hit]
    return {"flags": flags}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--sites", type=int, default=1)
    parser.add_argument("--trucks", type=int, default=20)
    parser.add_argument("--days", type=int, default=5)
    parser.add_argument("--start", type=date.fromisoformat, default=date(2026, 11, 2))
    parser.add_argument("--out", type=Path, help="write here instead of standard output")
    args = parser.parse_args(argv)
    text = json.dumps(generate(seed=args.seed, sites=args.sites, trucks=args.trucks, days=args.days, start=args.start),
                      indent=2, ensure_ascii=False) + "\n"
    if args.out:
        args.out.write_text(text, encoding="utf-8", newline="\n")
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
