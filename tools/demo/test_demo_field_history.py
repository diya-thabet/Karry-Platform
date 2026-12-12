"""The shifts and tickets of the demo history (P3.15): consistent with its fuel history and sendable by a tablet."""
import json
import unittest
from collections import Counter
from datetime import datetime
from decimal import Decimal
from pathlib import Path

import build_demo_history

HISTORY = build_demo_history.build()


class DemoFieldHistoryTests(unittest.TestCase):
    def test_the_committed_file_is_what_the_builder_makes(self):
        committed = json.loads(Path(build_demo_history.DEFAULT_OUT).read_text(encoding="utf-8"))
        self.assertEqual(committed, json.loads(json.dumps(HISTORY)))

    def test_every_machine_anomaly_has_shifts_on_its_day(self):
        days = {(s["asset_id"], s["at"][:10]) for s in HISTORY["shiftStarts"]}
        for anomaly in HISTORY["seeded"]:
            if "asset_id" in anomaly:
                self.assertIn((anomaly["asset_id"], anomaly.get("day") or anomaly["from_day"]), days)

    def test_a_machines_meter_never_jumps_or_goes_back_between_shifts(self):
        last = {}
        for start, end in zip(HISTORY["shiftStarts"], HISTORY["shiftEnds"]):
            self.assertEqual(start["root_id"], end["root_id"])
            self.assertEqual(Decimal(start["value"]), last.get(start["asset_id"], Decimal(start["value"])))
            self.assertTrue(0 <= Decimal(end["value"]) - Decimal(start["value"]) <= Decimal("12.5"))
            last[start["asset_id"]] = Decimal(end["value"])

    def test_a_refuels_reading_fits_the_shift_around_it(self):
        shifts = {(s["asset_id"], s["at"][:10]): (Decimal(s["value"]), Decimal(e["value"]))
                  for s, e in zip(HISTORY["shiftStarts"], HISTORY["shiftEnds"])}
        for refuel in HISTORY["dispenses"]:
            span = shifts.get((refuel["asset_id"], refuel["at"][:10]))
            if span:
                self.assertTrue(span[0] <= Decimal(refuel["meter"]) <= span[1], refuel["id"])

    def test_an_operator_is_on_one_machine_at_a_time_and_a_site_needs_at_most_two(self):
        taken = Counter((s["site_id"], s["operator"], s["at"]) for s in HISTORY["shiftStarts"])
        self.assertEqual(max(taken.values()), 1)
        self.assertLess(max(s["operator"] for s in HISTORY["shiftStarts"]), 2)

    def test_tickets_are_numbered_in_the_order_they_were_printed_and_fit_one_block(self):
        tickets = HISTORY["tickets"]
        self.assertEqual([t["number"] for t in tickets], list(range(1, len(tickets) + 1)))
        self.assertEqual(tickets, sorted(tickets, key=lambda t: datetime.fromisoformat(t["at"])))
        self.assertLessEqual(len(tickets), 500)


if __name__ == "__main__":
    unittest.main()
