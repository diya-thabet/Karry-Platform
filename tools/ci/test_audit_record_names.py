#!/usr/bin/env python3
"""Every kind of record and event the server writes to the audit trail has a name in the portal (UI review W-10)."""
from __future__ import annotations

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
MODULES = ROOT / "src" / "backend" / "Modules"
AUDIT = ROOT / "src" / "frontend" / "apps" / "portal" / "src" / "audit"
SUBJECT = re.compile(r'\[AuditSubject\("([a-z_]+)"')
EVENT = re.compile(r'\[EventType\("([a-z_.]+\.v[0-9]+)"\)')


def written_by_the_server(declaration: re.Pattern[str]) -> set[str]:
    sources = (path for path in MODULES.rglob("*.cs") if "Tests" not in path.as_posix() and "/obj/" not in path.as_posix())
    return {name for path in sources for name in declaration.findall(path.read_text(encoding="utf-8-sig"))}


def listed(file: str) -> set[str]:
    return set(re.findall(r'^  "([a-z0-9_.]+)",$', (AUDIT / file).read_text(encoding="utf-8"), re.MULTILINE))


class AuditRecordNameTests(unittest.TestCase):
    def test_the_portal_lists_exactly_the_kinds_of_record_the_server_writes(self):
        records = listed("records.ts")

        self.assertGreater(len(records), 30)
        self.assertEqual(records, written_by_the_server(SUBJECT))

    def test_the_portal_lists_exactly_the_events_the_server_writes(self):
        events = listed("events.ts")

        self.assertGreater(len(events), 100)
        self.assertEqual(events, written_by_the_server(EVENT))


if __name__ == "__main__":
    unittest.main()
