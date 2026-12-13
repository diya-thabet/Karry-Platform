#!/usr/bin/env python3
"""Every kind of record the server writes to the audit trail has a name in the portal (UI review W-10)."""
from __future__ import annotations

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
MODULES = ROOT / "src" / "backend" / "Modules"
RECORDS = ROOT / "src" / "frontend" / "apps" / "portal" / "src" / "audit" / "records.ts"
SUBJECT = re.compile(r'\[AuditSubject\("([a-z_]+)"')


def server_types() -> set[str]:
    sources = (path for path in MODULES.rglob("*.cs") if "Tests" not in path.as_posix() and "/obj/" not in path.as_posix())
    return {name for path in sources for name in SUBJECT.findall(path.read_text(encoding="utf-8-sig"))}


class AuditRecordNameTests(unittest.TestCase):
    def test_the_portal_lists_exactly_the_kinds_of_record_the_server_writes(self):
        listed = set(re.findall(r'^  "([a-z_]+)",$', RECORDS.read_text(encoding="utf-8"), re.MULTILINE))

        self.assertGreater(len(listed), 30)
        self.assertEqual(listed, server_types())


if __name__ == "__main__":
    unittest.main()
