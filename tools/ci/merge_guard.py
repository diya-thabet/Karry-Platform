#!/usr/bin/env python3
"""Merge guard: the only way the agent merges a pull request (merge rule D29).

Until GitHub branch protection is available (needs GitHub Pro on a private repository), this script enforces
the same rules client-side:
  1. every required check is present on the PR head and has passed (waits while checks are running);
  2. a PR touching a sensitive area is merged only with --owner-approved (the owner said so explicitly);
  3. squash merge, branch deleted.

Usage: merge_guard.py <pr-number> [--owner-approved] [--dry-run]
"""
from __future__ import annotations

import argparse
import fnmatch
import json
import subprocess
import sys
import time

REQUIRED_CHECKS = (
    "tooling", "backend", "architecture", "frontend", "local-stack", "security", "tenant-isolation", "authorization",
    "openapi-diff", "links and anchors",
)

# Sensitive areas (CODEOWNERS, sub-phases §2.3): Tenancy, Identity, Trust, Billing, Sync, ledger migrations, CI security.
SENSITIVE_PATTERNS = (
    "src/backend/Modules/Tenancy/*",
    "src/backend/Modules/Identity/*",
    "src/backend/Modules/Trust/*",
    "src/backend/Modules/Billing/*",
    "src/backend/Karry.BuildingBlocks/*",
    "src/frontend/packages/offline/*",
    "src/frontend/packages/crypto/*",
    "*/Migrations/*ledger*",
    ".github/workflows/*",
    ".github/CODEOWNERS",
    "tools/ci/*",
    "deploy/*",
    "renovate.json",
)

PASSING = {"SUCCESS", "NEUTRAL", "SKIPPED"}
PENDING = {"PENDING", "QUEUED", "IN_PROGRESS", "EXPECTED", "WAITING", "REQUESTED"}


def sensitive_files(paths: list[str]) -> list[str]:
    return [p for p in paths if any(fnmatch.fnmatch(p, pattern) for pattern in SENSITIVE_PATTERNS)]


def blocks(states: list[str]) -> bool:
    """A check blocks when any of its runs ended in a state that is neither passing nor still running."""
    return any(s not in PASSING | PENDING for s in states)


def required_failures(by_name: dict[str, list[str]]) -> list[str]:
    return [describe(name, by_name[name]) for name in REQUIRED_CHECKS if blocks(by_name.get(name, []))]


def required_pending(by_name: dict[str, list[str]]) -> list[str]:
    """Required checks still running or not reported; one that already failed is a failure, not a wait."""
    pending = []
    for name in REQUIRED_CHECKS:
        states = by_name.get(name)
        if not states:
            pending.append(f"{name}: not reported yet")
        elif not blocks(states) and not PENDING.isdisjoint(states):
            pending.append(describe(name, states))
    return pending


def describe(name: str, states: list[str]) -> str:
    return f"{name}: {', '.join(states)}"


def evaluate_checks(checks: list[dict[str, str]]) -> tuple[str, list[str]]:
    """Return ("pass" | "pending" | "fail", reasons) for the required checks.

    `checks` items have "name" and "state" (gh pr checks --json name,state). If a check ran several times,
    any failure counts as failure.
    """
    by_name: dict[str, list[str]] = {}
    for check in checks:
        by_name.setdefault(check["name"], []).append(check["state"].upper())

    # Any other failing check (e.g. spikes) also blocks.
    others = [describe(name, states) for name, states in by_name.items() if name not in REQUIRED_CHECKS and blocks(states)]
    failures = required_failures(by_name) + others
    if failures:
        return "fail", failures
    pending = required_pending(by_name)
    if pending:
        return "pending", pending
    return "pass", []


def gh(*args: str) -> str:
    return subprocess.run(["gh", *args], check=True, capture_output=True, text=True).stdout


def parse_checks(returncode: int, stdout: str, stderr: str) -> list[dict[str, str]]:
    """Interpret `gh pr checks --json`: exit 0 = all passed, 1 = some failed, 8 = some pending (all print JSON);
    "no checks reported" means none have started yet. Anything else is an error (fail closed)."""
    if "no checks reported" in stderr:
        return []
    if returncode in (0, 1, 8) and stdout.strip():
        return json.loads(stdout)
    raise RuntimeError(f"gh pr checks failed (exit {returncode}): {stderr.strip()}")


def pr_checks(pr: int) -> list[dict[str, str]]:
    result = subprocess.run(["gh", "pr", "checks", str(pr), "--json", "name,state"], capture_output=True, text=True)
    return parse_checks(result.returncode, result.stdout, result.stderr)


def refuse(reason: str, details: list[str]) -> None:
    print(f"REFUSED: {reason}:", file=sys.stderr)
    for detail in details:
        print(f"  {detail}", file=sys.stderr)


def wait_for_checks(pr: int, timeout: int) -> tuple[str, list[str]]:
    """The verdict once the checks pass or fail, or the pending one when `timeout` seconds are over."""
    deadline = time.monotonic() + timeout
    while True:
        verdict, reasons = evaluate_checks(pr_checks(pr))
        if verdict != "pending" or time.monotonic() > deadline:
            return verdict, reasons
        time.sleep(20)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("pr", type=int)
    parser.add_argument("--owner-approved", action="store_true", help="the owner explicitly approved this PR")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--timeout", type=int, default=1800, help="seconds to wait for checks")
    args = parser.parse_args(argv)

    files = json.loads(gh("pr", "view", str(args.pr), "--json", "files"))["files"]
    touched = sensitive_files([f["path"] for f in files])
    if touched and not args.owner_approved:
        refuse(f"PR #{args.pr} touches sensitive areas and needs the owner's explicit approval", touched)
        return 3

    verdict, reasons = wait_for_checks(args.pr, args.timeout)
    if verdict != "pass":
        refuse(f"PR #{args.pr} checks are not green ({verdict})", reasons)
        return 1

    print(f"PR #{args.pr}: all required checks passed{' (owner-approved sensitive change)' if touched else ''}.")
    if args.dry_run:
        return 0
    title = json.loads(gh("pr", "view", str(args.pr), "--json", "title"))["title"]
    gh("pr", "merge", str(args.pr), "--squash", "--delete-branch", "--subject", f"{title} (#{args.pr})")
    print(f"PR #{args.pr} merged.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
