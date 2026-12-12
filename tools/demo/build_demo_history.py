#!/usr/bin/env python3
"""The history the demo company generator replays (Phase 3, P3.15, ADR-0054).

One fuel history made by `generate_fuel.py` (the same generator and oracle P3.10 was checked against): two sites with a tank
and a bowser each, 40 machines, 120 days of deliveries, refuels and dips, with the anomalies seeded in `seeded`. 120 days, not
90: the savings baseline is a machine's first three calendar months of use, and the compared month comes after them.
`demo_field_history.py` then adds the shifts and the weighbridge tickets.
The answers (`golden`) are left out: the file is data to replay, not a test vector. Deterministic: same seed, same bytes.

Usage: build_demo_history.py [--out src/backend/Karry.Host/Demo/demo-fuel.json]
"""
from __future__ import annotations

import argparse
import json
import sys
from datetime import date
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import demo_field_history  # noqa: E402
import generate_fuel  # noqa: E402

SEED = 7
SITES = 2
MACHINES_PER_SITE = 20
DAYS = 120
START = date(2026, 8, 10)
DEFAULT_OUT = Path(__file__).parents[2] / "src" / "backend" / "Karry.Host" / "Demo" / "demo-fuel.json"


def build() -> dict:
    history = generate_fuel.generate(seed=SEED, sites=SITES, machines=MACHINES_PER_SITE, days=DAYS, start=START)
    history.pop("golden")
    return demo_field_history.add(history, SEED)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT)
    args = parser.parse_args(argv)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(build(), separators=(",", ":"), sort_keys=True, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
