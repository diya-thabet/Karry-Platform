#!/usr/bin/env python3
"""Mutation check per integrity rule (P3.7, P3.10): break one rule on purpose and see a test fail.

Each mutation is one small change to the line that decides a field, weighbridge or fuel rule, with the test class that must
catch it. The classes first run unchanged and must pass: otherwise a failure later would prove nothing. Then, for each
mutation, its class runs and the rule is covered when a test of it really fails. A build error, or only tests that
failed at 0 ms (the test host did not start), is inconclusive, never a success; such a run is tried again, up to three
times, while a pass or a real failure is taken as it comes. The file is put back whatever happens.

Needs Docker. Long: each rule runs its whole test class, and every class runs once unchanged first.

Usage: python3 tools/ci/rule_mutations.py [--rule RULE-WB-01 ...]
"""
from __future__ import annotations

import argparse
import pathlib
import re
import subprocess
import sys
from typing import NamedTuple

ROOT = pathlib.Path(__file__).resolve().parents[2]
MODULES = "src/backend/Modules"
WEIGHBRIDGE = f"{MODULES}/Weighbridge/Karry.Modules.Weighbridge"
FUEL = f"{MODULES}/Fuel/Karry.Modules.Fuel"
FIELD_OPS = f"{MODULES}/FieldOps/Karry.Modules.FieldOps"
HOST_TESTS = "tests/Karry.Host.IntegrationTests"


class Mutation(NamedTuple):
    rule: str
    path: str
    old: str
    new: str
    caught_by: str
    suite: str = ""

    @property
    def project(self) -> str:
        """The test project to run: the changed module's own, unless another suite is named."""
        module = self.path.split("/")[3]
        return self.suite or f"{MODULES}/{module}/Karry.Modules.{module}.Tests"

    @property
    def test_class(self) -> str:
        return f"{self.project.rsplit('/', 1)[-1]}.{self.caught_by}"


def _judging(rule: str, old: str, new: str) -> Mutation:
    return Mutation(rule, f"{WEIGHBRIDGE}.Application/TicketRuleJudging.cs", old, new, "TicketIssuingTests")


def _patterns(rule: str, old: str, new: str) -> Mutation:
    return Mutation(rule, f"{FUEL}.Application/RefuelPatterns.cs", old, new, "RefuelPatternsTests")


def _field(rule: str, old: str, new: str) -> Mutation:
    return Mutation(rule, f"{FIELD_OPS}.Application/IntegrityFindings.cs", old, new, "ShiftEntryHandlersTests")


DETECTION = f"{WEIGHBRIDGE}.Domain/TicketDetection.cs"

MUTATIONS = (
    Mutation("RULE-FO-01", f"{FIELD_OPS}.Domain/Continuity.cs", "expected != after.StartValue ?", "expected > after.StartValue ?", "ContinuityTests"),
    Mutation("RULE-FO-02", f"{FIELD_OPS}.Domain/ShiftEntries.cs", "return delta < 0 ||", "return delta < -100 ||", "ShiftEntryHandlersTests"),
    Mutation("RULE-FO-03", f"{FIELD_OPS}.Domain/ClockSkew.cs", "offset.Duration() > tolerance)", "offset.Duration() > tolerance * 1000)", "ClockSkewTests"),
    _field("RULE-FO-04", "if (outside > margin)", "if (outside > margin * 1000)"),
    _field("RULE-FO-05", "captured ? [] : [new Finding", "!captured ? [] : [new Finding"),
    _field("RULE-FO-06", "var reused = others.Count > 0 || sameAsStart;", "var reused = others.Count > 100 || sameAsStart;"),
    Mutation("RULE-FO-07", f"{MODULES}/Sync/Karry.Modules.Sync.Application/SyncUploads.cs", "foreach (var command in kept)\n",
             "foreach (var command in kept.Skip(1000))\n", "SyncBatchesTests", HOST_TESTS),
    Mutation("RULE-FO-08", f"{FIELD_OPS}.Application/MissingEnds.cs", "now - grace, Batch,", "now - LookBack, Batch,", "ShiftEntryHandlersTests"),
    Mutation("RULE-FO-09", f"{MODULES}/Identity/Karry.Modules.Identity.Infrastructure/FieldSigners.cs", "r.SiteId == siteId", "r.SiteId != siteId",
             "Api.FieldSignersTests"),
    Mutation("RULE-FO-10", f"{FIELD_OPS}.Application/IntegrityFindings.cs", "Required: true } template", "Required: false } template",
             "ChecklistSubmissionHandlersTests"),
    Mutation("RULE-FO-11", f"{MODULES}/Integrity/Karry.Modules.Integrity.Application/Settlements.cs", "now - IntegrityFlag.SettleWithin,",
             "now - IntegrityFlag.SettleWithin - IntegrityFlag.SettleWithin,", "FlagsTests"),
    Mutation("RULE-WB-01", DETECTION, "percent > tolerancePercent ?", "percent < tolerancePercent ?", "TicketDetectionTests"),
    Mutation("RULE-WB-02", DETECTION, "netKg > maxPayloadKg;", "netKg > maxPayloadKg + 100_000m;", "TicketDetectionTests"),
    Mutation("RULE-WB-03", DETECTION, ".TotalMinutes < minMinutes);", ".TotalMinutes < 0m);", "TicketIssuingTests"),
    _judging("RULE-WB-04", "is not false)", "is not null)"),
    _judging("RULE-WB-05", "!SignedPayloads.HasCapture(payload, photo)", "SignedPayloads.HasCapture(payload, photo)"),
    Mutation("RULE-WB-06", f"{WEIGHBRIDGE}.Domain/ReversalRates.cs", "w.Rate > usual", "w.Rate > usual * 100", "ReversalRatesTests"),
    _judging("RULE-WB-07", "&& ticket.Flags.Contains(TicketFlags.BlockedCustomerOverride)", "&& !ticket.Flags.Contains(TicketFlags.BlockedCustomerOverride)"),
    Mutation("RULE-WB-09", f"{WEIGHBRIDGE}.Application/Trucks.cs", "truck.Status == TruckStatus.Unverified\n", "truck.Status == TruckStatus.Archived\n", "TrucksApiTests"),
    Mutation("RULE-FUEL-01", f"{FUEL}.Domain/Deliveries.cs", "> tolerancePercent * delivered;", "> tolerancePercent * delivered * 100m;", "DeliveryCommandTests"),
    Mutation("RULE-FUEL-02", f"{FUEL}.Domain/Dispenses.cs", "litres > tank * (1m + (marginPercent / 100m));", "litres > tank * 100m;", "DispenseCommandTests"),
    Mutation("RULE-FUEL-03", f"{FUEL}.Application/RefuelMeterJudging.cs", "reading < before.Value - tolerance", "reading < before.Value - tolerance - 100_000m", "RefuelPatternsTests"),
    Mutation("RULE-FUEL-04", f"{FUEL}.Domain/Reconciliations.cs", "Exceeds = size > tolerance &&", "Exceeds = size > tolerance * 1000 &&", "ReconciliationTests"),
    Mutation("RULE-FUEL-05", f"{FUEL}.Domain/Consumption.cs", "baseline.DeviationOf(rate) > allowed &&", "baseline.DeviationOf(rate) > allowed * 100 &&", "ConsumptionTests"),
    _patterns("RULE-FUEL-06", "used >= 0 && used < minimum", "used >= 0 && used < 0"),
    _patterns("RULE-FUEL-07", "is not false)", "is not null)"),
    _patterns("RULE-FUEL-08", "return count >= needed", "return count > needed"),
)


def mutate(text: str, mutation: Mutation) -> str:
    """The file with the mutation applied; the line to change must be there exactly once."""
    found = text.count(mutation.old)
    if found != 1:
        raise ValueError(f"{mutation.rule}: expected {mutation.old!r} once in {mutation.path}, found {found}")
    return text.replace(mutation.old, mutation.new)


FAILED = re.compile(r"^failed (\S+) \(([^)]*)\)\s*$", re.MULTILINE)


def verdict(output: str, test_class: str) -> tuple[str, list[str]]:
    """("killed" | "survived" | "inconclusive", the class's tests that really failed) from a test run's output."""
    if "Test run summary:" not in output:
        return "inconclusive", []
    failed = FAILED.findall(output)
    real = sorted({name for name, took in failed if took != "0ms" and name.startswith(f"{test_class}.")})
    if real:
        return "killed", real
    return ("inconclusive" if failed else "survived"), []


ATTEMPTS = 3


def dotnet_test(mutation: Mutation) -> str:
    command = ["dotnet", "test", mutation.project, "--", "--filter-class", mutation.test_class]
    run = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    return run.stdout + run.stderr


def run_class(mutation: Mutation, test=dotnet_test) -> tuple[str, list[str]]:
    """The verdict on the mutation's test class, on the code as it is now; a run that proves nothing is tried again."""
    for _ in range(ATTEMPTS):
        result, names = verdict(test(mutation), mutation.test_class)
        if result != "inconclusive":
            break
    return result, names


def check(mutation: Mutation) -> tuple[str, list[str]]:
    path = ROOT / mutation.path
    original = path.read_bytes()
    # The patterns are written with line feeds; a checkout may hold either.
    text = original.decode("utf-8-sig").replace("\r\n", "\n")
    try:
        path.write_bytes(mutate(text, mutation).encode("utf-8"))
        return run_class(mutation)
    finally:
        path.write_bytes(original)


def unsound(chosen: list[Mutation]) -> list[str]:
    """The test classes that do not pass on the code as it is: their failures could not be told from a mutation's."""
    classes = {m.test_class: m for m in chosen}
    return sorted(name for name, mutation in classes.items() if run_class(mutation)[0] != "survived")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--rule", action="append", help="only this rule (repeatable)")
    args = parser.parse_args(argv)
    chosen = [m for m in MUTATIONS if not args.rule or m.rule in args.rule]
    broken = unsound(chosen)
    if broken:
        print("These test classes do not pass unchanged, nothing was mutated: " + ", ".join(broken))
        return 2
    missed = 0
    for mutation in chosen:
        result, tests = check(mutation)
        missed += result != "killed"
        print(f"{mutation.rule}: {result}" + "".join(f"\n    {name}" for name in tests), flush=True)
    print(f"{len(chosen) - missed} of {len(chosen)} rules caught by a test")
    return 1 if missed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
