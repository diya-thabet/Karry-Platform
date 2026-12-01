#!/usr/bin/env python3
"""Shift data generator (Phase 2, P2.0): realistic shift entries with meter readings and known anomalies.

N sites × M assets × D days of three 8-hour shifts (06–14, 14–22, 22–06, the night shift crossing midnight). Each
entry has a start and an end reading of the asset's meter (hours or kilometres, unit always explicit, decimals as
strings), device times, a photo hash per reading, the operator and the site's shared tablet.

A configurable share of entries carries one anomaly, chosen among the kinds the field rules must detect:
- `continuity_gap`   start ≠ the previous entry's end, with no meter event (RULE-FO-01);
- `negative_delta`   end < start (RULE-FO-02);
- `oversized_delta`  an hour meter advancing more than the shift length + 0.5 h (RULE-FO-02);
- `clock_skew`       the tablet's clock off by more than 10 minutes (RULE-FO-03);
- `reused_photo`     the end photo is the hash of an earlier photo (RULE-FO-06);
- `missing_end`      the shift was never closed (RULE-FO-08).
`expected_flags` is the ground truth a rule engine must find. `edge_cases` lists what it must NOT flag:
`crosses_midnight`, and `meter_replacement` (a recorded meter event, so the reset to a low reading is legitimate).

Readings chain from the previous entry's recorded end, so each anomaly shows on its own entry only.
The output is deterministic from the seed (same arguments → same bytes), so a failing test can be replayed.

Usage: generate_shifts.py [--seed 1] [--sites 2] [--assets 5] [--days 7] [--start 2026-11-02]
                          [--anomaly-rate 0.05] [--anomalies kind,kind] [--replacement-rate 0.005] [--out FILE]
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

ANOMALIES = ("continuity_gap", "negative_delta", "oversized_delta", "clock_skew", "reused_photo", "missing_end")
SHIFTS = (("morning", time(6)), ("afternoon", time(14)), ("night", time(22)))
SHIFT_HOURS = 8
SKEW_LIMIT = timedelta(minutes=10)  # RULE-FO-03
TENTH = Decimal("0.1")


class Generator:
    def __init__(self, seed: int) -> None:
        self.rng = random.Random(seed)

    def id(self) -> str:
        # UUIDv7 layout (version and variant bits set by hand: Python 3.12's uuid module has no version 7)
        bits = self.rng.getrandbits(128) & ~(0xF << 76) & ~(0x3 << 62)
        return str(uuid.UUID(int=bits | (0x7 << 76) | (0x2 << 62)))

    def sha256(self) -> str:
        return f"sha256:{self.rng.getrandbits(256):064x}"

    def amount(self, low: float, high: float) -> Decimal:
        return Decimal(str(round(self.rng.uniform(low, high), 1)))


def iso(moment: datetime) -> str:
    return moment.isoformat(timespec="seconds")


@dataclass(frozen=True)
class Plan:
    """What to generate: the arguments of `generate`."""
    seed: int = 1
    sites: int = 2
    assets: int = 5
    days: int = 7
    start: date = date(2026, 11, 2)
    anomaly_rate: float = 0.05
    anomalies: tuple[str, ...] = ANOMALIES
    replacement_rate: float = 0.005

    def check(self) -> None:
        unknown = set(self.anomalies) - set(ANOMALIES)
        if unknown:
            raise ValueError(f"unknown anomalies: {', '.join(sorted(unknown))}")
        if not (0 <= self.anomaly_rate <= 1 and 0 <= self.replacement_rate <= 1):
            raise ValueError("rates are between 0 and 1")
        if min(self.sites, self.assets, self.days) < 1:
            raise ValueError("sites, assets and days are at least 1")

    def meta(self) -> dict:
        return {"generator": "tools/demo/generate_shifts.py", "seed": self.seed, "sites": self.sites,
                "assets": self.assets, "days": self.days, "start": self.start.isoformat(),
                "anomalyRate": self.anomaly_rate, "anomalies": list(self.anomalies),
                "replacementRate": self.replacement_rate, "shiftHours": SHIFT_HOURS,
                "skewLimitMinutes": SKEW_LIMIT.seconds // 60}


@dataclass
class Meter:
    """An asset's meter as the shifts go by: its unit and its current reading."""
    asset: dict
    hours: bool
    reading: Decimal

    @property
    def unit(self) -> str:
        return self.asset["meter"]["unit"]


@dataclass(frozen=True)
class Slot:
    """One shift of one day: its index in the day, name, dates and the anomaly drawn for it."""
    day: int
    index: int
    name: str
    started: datetime
    kind: str | None

    @property
    def ended(self) -> datetime:
        return self.started + timedelta(hours=SHIFT_HOURS)


class _Run:
    """One generation. Every random draw happens in a fixed order, so a seed always gives the same bytes."""

    def __init__(self, plan: Plan) -> None:
        self.plan = plan
        self.g = Generator(plan.seed)
        self.sites: list[dict] = []
        self.assets: list[dict] = []
        self.entries: list[dict] = []
        self.events: list[dict] = []
        self.photos: list[str] = []

    def result(self) -> dict:
        for s in range(self.plan.sites):
            site = self.site(s)
            for a in range(self.plan.assets):
                self.history(site, self.asset(site, s, a))
        return {"meta": self.plan.meta(), "sites": self.sites, "assets": self.assets, "meterEvents": self.events,
                "entries": self.entries}

    def site(self, s: int) -> dict:
        g = self.g
        site = {"id": g.id(), "name": f"Site {s + 1}", "deviceId": g.id(),
                "operators": [g.id() for _ in range(len(SHIFTS) * 2)]}
        self.sites.append(site)
        return site

    def asset(self, site: dict, s: int, a: int) -> Meter:
        g = self.g
        hours = a % 3 != 2  # two in three assets have an hour meter, the others an odometer
        asset = {"id": g.id(), "siteId": site["id"], "code": f"S{s + 1}-A{a + 1:02d}",
                 "meter": {"unit": "h" if hours else "km",
                           "initial": str(g.amount(500, 20000) if hours else g.amount(10000, 300000))}}
        self.assets.append(asset)
        return Meter(asset, hours, Decimal(asset["meter"]["initial"]))

    def history(self, site: dict, meter: Meter) -> None:
        # Only hour meters have a shift limit, so an odometer never gets an oversized delta.
        kinds = tuple(k for k in self.plan.anomalies if meter.hours or k != "oversized_delta")
        for d in range(self.plan.days):
            for n, (name, begins) in enumerate(SHIFTS):
                started = datetime.combine(self.plan.start + timedelta(days=d), begins, ZONE)
                self.entries.append(self.entry(site, meter, Slot(d, n, name, started, self.anomaly(kinds))))

    def anomaly(self, kinds: tuple[str, ...]) -> str | None:
        return self.g.rng.choice(kinds) if kinds and self.g.rng.random() < self.plan.anomaly_rate else None

    def entry(self, site: dict, meter: Meter, slot: Slot) -> dict:
        edge = ["crosses_midnight"] if slot.ended.date() != slot.started.date() else []
        if self.g.rng.random() < self.plan.replacement_rate:
            self.replace(meter, slot)
            edge.append("meter_replacement")

        first, last = self.readings(meter, slot.kind)
        skew = self.skew(slot.kind)
        start_photo, end_photo, kind = self.photos_for(slot.kind)
        entry = {
            "id": self.g.id(), "siteId": site["id"], "assetId": meter.asset["id"], "deviceId": site["deviceId"],
            "operatorId": site["operators"][(slot.day * len(SHIFTS) + slot.index) % len(site["operators"])],
            "shift": slot.name, "date": (self.plan.start + timedelta(days=slot.day)).isoformat(),
            "unit": meter.unit,
            "start": {"reading": str(first), "at": iso(slot.started), "deviceTime": iso(slot.started + skew),
                      "photo": start_photo},
            "end": None,
            "expected_flags": [kind] if kind else [],
            "edge_cases": edge,
        }
        if kind == "missing_end":
            meter.reading = first + self.delta(meter.hours)
        else:
            entry["end"] = {"reading": str(last), "at": iso(slot.ended), "deviceTime": iso(slot.ended + skew),
                            "photo": end_photo}
            self.photos.append(end_photo)
            meter.reading = last
        return entry

    def replace(self, meter: Meter, slot: Slot) -> None:
        """A recorded meter replacement half an hour before the shift: the new meter starts low."""
        new = self.g.amount(0, 5)
        self.events.append({"id": self.g.id(), "assetId": meter.asset["id"], "type": "meter_replacement",
                            "at": iso(slot.started - timedelta(minutes=30)), "unit": meter.unit,
                            "oldFinal": str(meter.reading), "newInitial": str(new)})
        meter.reading = new

    def readings(self, meter: Meter, kind: str | None) -> tuple[Decimal, Decimal]:
        """The start (the meter's reading, or beyond it for a gap) and the end (start + the shift's delta)."""
        first = meter.reading
        if kind == "continuity_gap":
            first = meter.reading + self.g.amount(0.5, 20 if meter.hours else 200)
        if meter.hours and kind == "oversized_delta":
            delta = self.g.amount(SHIFT_HOURS + 1, SHIFT_HOURS + 6)
        else:
            delta = self.delta(meter.hours)
        if kind == "negative_delta":
            delta = -self.g.amount(0.5, 10)
        return first, first + delta

    def delta(self, hours: bool) -> Decimal:
        """An ordinary shift's advance: 4 to 8 hours, or 20 to 120 km."""
        return self.g.amount(4, SHIFT_HOURS) if hours else self.g.amount(20, 120)

    def skew(self, kind: str | None) -> timedelta:
        """The tablet's clock: within a minute and a half, or 11 minutes to 2 hours off for a skew."""
        skew = timedelta(seconds=self.g.rng.randint(-90, 90))
        if kind == "clock_skew":
            skew = timedelta(minutes=self.g.rng.randint(11, 120) * self.g.rng.choice((-1, 1)))
        return skew

    def photos_for(self, kind: str | None) -> tuple[str, str, str | None]:
        """The start and end photos; a reused end photo needs an earlier one, else the entry stays clean."""
        start_photo = self.g.sha256()
        reuse = kind == "reused_photo"
        end_photo = self.g.rng.choice(self.photos) if reuse and self.photos else self.g.sha256()
        if reuse and not self.photos:
            kind = None  # nothing to reuse yet: the very first entry stays clean
        self.photos.append(start_photo)
        return start_photo, end_photo, kind


ZONE = timezone.utc  # the pilot sites are on UTC+00:00; the offset is written out in every timestamp


def generate(*, seed: int = 1, sites: int = 2, assets: int = 5, days: int = 7, start: date = date(2026, 11, 2),
             anomaly_rate: float = 0.05, anomalies: tuple[str, ...] = ANOMALIES,
             replacement_rate: float = 0.005) -> dict:
    plan = Plan(seed, sites, assets, days, start, anomaly_rate, anomalies, replacement_rate)
    plan.check()
    return _Run(plan).result()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--sites", type=int, default=2)
    parser.add_argument("--assets", type=int, default=5)
    parser.add_argument("--days", type=int, default=7)
    parser.add_argument("--start", type=date.fromisoformat, default=date(2026, 11, 2))
    parser.add_argument("--anomaly-rate", type=float, default=0.05)
    parser.add_argument("--anomalies", default=",".join(ANOMALIES), help="comma-separated kinds to draw from")
    parser.add_argument("--replacement-rate", type=float, default=0.005)
    parser.add_argument("--out", type=Path, help="write here instead of standard output")
    args = parser.parse_args(argv)

    try:
        data = generate(seed=args.seed, sites=args.sites, assets=args.assets, days=args.days, start=args.start,
                        anomaly_rate=args.anomaly_rate,
                        anomalies=tuple(k for k in args.anomalies.split(",") if k),
                        replacement_rate=args.replacement_rate)
    except ValueError as error:
        parser.error(str(error))
    text = json.dumps(data, indent=1, sort_keys=True) + "\n"
    if args.out:
        args.out.write_text(text, encoding="utf-8")
        flagged = sum(1 for e in data["entries"] if e["expected_flags"])
        print(f"{len(data['entries'])} entries, {flagged} with an anomaly → {args.out}", file=sys.stderr)
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
