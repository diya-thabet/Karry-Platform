#!/usr/bin/env python3
"""Shifts and weighbridge tickets of the demo company, laid over its fuel history (Phase 3, P3.15, ADR-0054).

Small on purpose, so the company is still made in minutes:
- shifts only around each seeded machine anomaly (the refuels and shift photos the integrity dashboard drills into),
  plus three early days of one machine without one at each site. Readings come from the machine's own refuels, so the
  meter rules have nothing to say about them;
- tickets only for the first site, on two early days and the last ten. Three seeded anomalies are flagged: a tare
  deviation, an overload and a too-quick turnaround (RULE-WB-01 to 03). The generator's others are not: a manual weight
  without its photo is refused, the tickets name no customer, and the site's shifts cover the whole day.

Times: the sites are in Africa/Tunis (UTC+1, no summer time), the history is in UTC.
"""
from __future__ import annotations

import sys
import uuid
from collections import defaultdict
from datetime import date, datetime, time, timedelta, timezone
from decimal import ROUND_FLOOR, Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import generate_weighbridge  # noqa: E402

TUNIS = timedelta(hours=1)
SHIFT_BEGINS, SHIFT_ENDS = time(6), time(18)  # the company's clock
AROUND = 3  # days of shifts on each side of a machine's anomaly
EARLY_DAYS = (1, 2, 3)  # the machines without an anomaly; inside the days the generator's test replays
TICKET_EARLY_DAYS, TICKET_LAST_DAYS = 2, 10
TRUCKS = 4
TENTH = Decimal("0.1")


def instant(day: date, local: time) -> str:
    return (datetime.combine(day, local, tzinfo=timezone.utc) - TUNIS).isoformat(timespec="seconds")


def anomaly_spans(history: dict) -> dict[str, tuple[int, int]]:
    """The days around each machine's anomalies, as one run per machine."""
    start, days = date.fromisoformat(history["start"]), history["days"]
    spans: dict[str, list[int]] = defaultdict(list)
    for anomaly in (a for a in history["seeded"] if "asset_id" in a):
        at = (date.fromisoformat(anomaly.get("day") or anomaly["from_day"]) - start).days
        spans[anomaly["asset_id"]] += [max(0, at - AROUND), min(days - 1, at + AROUND)]
    return {asset: (min(span), max(span)) for asset, span in spans.items()}


def windows(history: dict) -> dict[str, tuple[int, int]]:
    """Each machine's one run of shift days (indexes into the history): one run, so its meter never jumps."""
    found = anomaly_spans(history)
    for site in sorted({asset["site_id"] for asset in history["assets"]}):
        clean = sorted((a for a in history["assets"] if a["site_id"] == site and a["id"] not in found), key=lambda a: a["code"])
        found[clean[0]["id"]] = (EARLY_DAYS[0], EARLY_DAYS[-1])
    return found


def readings(history: dict, asset_id: str) -> list[tuple[date, Decimal]]:
    """The meter as the machine's refuels saw it, oldest first."""
    rows = sorted((d for d in history["dispenses"] if d["asset_id"] == asset_id), key=lambda d: d["at"])
    return [(date.fromisoformat(d["at"][:10]), Decimal(d["meter"])) for d in rows]


def meter_by_day(history: dict, asset_id: str, first: date, last: date) -> dict[date, tuple[Decimal, Decimal]]:
    """The meter at the start and end of each day: a refuel day ends at its reading, and the hours between two refuels are
    spread over the days between them (a machine works the days it is not refuelled)."""
    seen = readings(history, asset_id)
    highest = {on: max(value for other, value in seen if other == on) for on, _ in seen}
    earlier = [on for on in highest if on < first]
    day = max(earlier) if earlier else min(min(highest), first)
    meter = highest[day] if earlier else seen[0][1].quantize(Decimal(1), rounding=ROUND_FLOOR)
    day += timedelta(days=1 if earlier else 0)
    spread: dict[date, tuple[Decimal, Decimal]] = {}
    while day <= last:
        refuel = min((on for on in highest if on >= day), default=None)
        target = max(highest[refuel], meter) if refuel else meter
        end = (meter + (target - meter) / ((refuel - day).days + 1 if refuel else 1)).quantize(TENTH)
        spread[day] = (meter.quantize(TENTH), end)
        meter, day = end, day + timedelta(days=1)
    return spread


def shifts(history: dict) -> tuple[list[dict], list[dict]]:
    """One day shift per machine and day; a day starts where the one before ended."""
    start = date.fromisoformat(history["start"])
    site_of = {asset["id"]: asset["site_id"] for asset in history["assets"]}
    busy: dict[tuple[str, date], int] = defaultdict(int)  # operators of a site already on a machine that day
    starts, ends = [], []
    for asset_id, (first, last) in sorted(windows(history).items()):
        days = [start + timedelta(days=offset) for offset in range(first, last + 1)]
        meters = meter_by_day(history, asset_id, days[0], days[-1])
        for day in days:
            operator = busy[(site_of[asset_id], day)]
            busy[(site_of[asset_id], day)] += 1
            entry = {"root_id": str(uuid.uuid5(uuid.NAMESPACE_OID, f"{asset_id}/{day}")), "asset_id": asset_id,
                     "site_id": site_of[asset_id], "operator": operator}
            starts.append({**entry, "at": instant(day, SHIFT_BEGINS), "value": str(meters[day][0]), "fuel": 70})
            ends.append({**entry, "at": instant(day, SHIFT_ENDS), "value": str(meters[day][1]), "fuel": 35})
    return starts, ends


def ticket_days(history: dict) -> list[date]:
    start, days = date.fromisoformat(history["start"]), history["days"]
    offsets = [*range(1, TICKET_EARLY_DAYS + 1), *range(days - TICKET_LAST_DAYS, days)]
    return [start + timedelta(days=offset) for offset in offsets]


def moved(at: str, days: dict[date, date]) -> str:
    """A pass's time on its day of the demo history, as UTC."""
    local = datetime.fromisoformat(at)
    return instant(days[local.date()], local.time())


def weighbridge(history: dict, seed: int) -> tuple[list[dict], list[dict]]:
    """The first site's trucks and tickets; a ticket's number is its place in the order it was printed."""
    targets = ticket_days(history)
    made = generate_weighbridge.generate(seed=seed, sites=1, trucks=TRUCKS, days=len(targets), start=date(2026, 11, 2))
    days = {date(2026, 11, 2) + timedelta(days=index): target for index, target in enumerate(targets)}
    site = sorted({asset["site_id"] for asset in history["assets"]})[0]
    trucks = [{"id": t["id"], "plate": t["plate"], "tare_kg": t["registered_tare_kg"], "max_payload_kg": t["max_payload_kg"],
               "axles": str(t["axles"])} for t in made["trucks"]]
    tickets = []
    for number, item in enumerate(sorted(made["tickets"], key=lambda t: (t["second_pass"]["at"], t["id"])), start=1):
        passes = {name: {"kg": item[name]["weight_kg"], "at": moved(item[name]["at"], days)} for name in ("first_pass", "second_pass")}
        tickets.append({"id": item["id"], "site_id": site, "number": number, "truck_id": item["truck_id"],
                        "at": passes["second_pass"]["at"], **passes})
    return trucks, tickets


def add(history: dict, seed: int) -> dict:
    history["shiftStarts"], history["shiftEnds"] = shifts(history)
    history["trucks"], history["tickets"] = weighbridge(history, seed)
    return history
