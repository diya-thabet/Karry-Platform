"""Tests of the rule mutation check: every rule has a mutation that still fits its code, and the verdicts are honest."""
import re
import unittest

import rule_mutations
from rule_mutations import ATTEMPTS, MUTATIONS, ROOT, mutate, run_class, verdict

CATALOG = ROOT / "src/backend/Modules/Integrity/Karry.Modules.Integrity.Domain/RuleCatalog.cs"


class MutationListTests(unittest.TestCase):
    def test_every_field_weighbridge_and_fuel_rule_of_the_catalog_has_a_mutation(self):
        catalog = set(re.findall(r'"(RULE-(?:FO|WB|FUEL)-\d\d)"', CATALOG.read_text(encoding="utf-8")))

        self.assertEqual(catalog, {m.rule for m in MUTATIONS})

    def test_every_mutation_fits_exactly_one_line_of_the_code_as_it_is(self):
        for mutation in MUTATIONS:
            with self.subTest(mutation.rule):
                text = (rule_mutations.ROOT / mutation.path).read_text(encoding="utf-8-sig")

                self.assertNotEqual(text, mutate(text, mutation))

    def test_a_line_that_moved_or_doubled_is_refused(self):
        mutation = MUTATIONS[0]

        for text in ("nothing of the rule", mutation.old * 2):
            with self.assertRaises(ValueError):
                mutate(text, mutation)


class VerdictTests(unittest.TestCase):
    SUMMARY = "\nTest run summary: Failed!\n"
    CLASS = "Karry.Tests.RuleTests"

    def test_a_test_of_the_rules_class_that_really_failed_catches_the_mutation(self):
        output = "failed Karry.Tests.RuleTests.A_rule_fires (1s 204ms)" + self.SUMMARY

        self.assertEqual(("killed", ["Karry.Tests.RuleTests.A_rule_fires"]), verdict(output, self.CLASS))

    def test_a_run_with_no_failure_means_the_mutation_survived(self):
        self.assertEqual(("survived", []), verdict("Test run summary: Passed!\n", self.CLASS))

    def test_a_host_that_did_not_start_a_build_error_or_another_classs_failure_proves_nothing(self):
        for output in ("failed Karry.Tests.RuleTests.A_rule_fires (0ms)" + self.SUMMARY, "failed Karry.Tests.OtherTests.It_timed_out (31s)" + self.SUMMARY, "error CS1002: ; expected"):
            self.assertEqual(("inconclusive", []), verdict(output, self.CLASS))


class RetryTests(unittest.TestCase):
    PASSED = "Test run summary: Passed!\n"
    NOT_STARTED = "Test run summary: Failed!\nfailed X (0ms)\n"

    def outputs(self, *runs):
        left = list(runs)
        return (lambda _: left.pop(0)), left

    def test_a_host_that_did_not_start_is_tried_again(self):
        test, left = self.outputs(self.NOT_STARTED, self.PASSED)

        self.assertEqual("survived", run_class(MUTATIONS[0], test)[0])
        self.assertEqual([], left)

    def test_a_pass_is_never_retried_and_a_dead_host_gives_up(self):
        test, left = self.outputs(self.PASSED, self.NOT_STARTED)
        self.assertEqual("survived", run_class(MUTATIONS[0], test)[0])
        self.assertEqual(1, len(left))

        test, left = self.outputs(*[self.NOT_STARTED] * (ATTEMPTS + 1))
        self.assertEqual("inconclusive", run_class(MUTATIONS[0], test)[0])
        self.assertEqual(1, len(left))


class MutationClassTests(unittest.TestCase):
    def test_every_mutation_names_a_test_class_that_exists(self):
        for mutation in MUTATIONS:
            with self.subTest(mutation.rule):
                # A class in a folder is named with its folder, as its namespace is ("Api.FieldSignersTests").
                source = ROOT / mutation.project / f"{mutation.caught_by.replace('.', '/')}.cs"

                self.assertIn(f"class {mutation.caught_by.rsplit('.', 1)[-1]}", source.read_text(encoding="utf-8-sig"))


if __name__ == "__main__":
    unittest.main()
