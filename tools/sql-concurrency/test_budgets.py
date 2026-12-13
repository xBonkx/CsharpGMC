"""Shape and internal-consistency checks for the S-1.05 speed budgets.

No SQL, no application build, no measurements: this only proves that the
declared budgets are complete, self-consistent and still tied to the recorded
.04 baseline and to the owner's draft section in the S-1 TODO. It does not
prove that any writer meets them.
"""
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
BUDGETS = Path(__file__).with_name("budgets.json")


def load():
    return json.loads(BUDGETS.read_text(encoding="utf-8"))


class BudgetChecks(unittest.TestCase):
    def setUp(self):
        self.budget = load()

    def test_required_sections(self):
        for key in ("id", "version", "date", "state", "source_baseline", "source_baseline_sha",
                    "source_todo_section", "baseline_commands", "provider_commands", "latency_ms",
                    "concurrency", "allocations", "repeatability", "load"):
            self.assertIn(key, self.budget, key)
        self.assertEqual("SQL-CONCUR-01.05", self.budget["id"])
        self.assertEqual(1, self.budget["version"])
        self.assertIn(self.budget["state"], ("provisional", "fixed"))

    def test_source_baseline_is_the_reported_one(self):
        baseline = self.budget["source_baseline"]
        self.assertTrue((ROOT / baseline).is_file(), baseline)
        self.assertEqual("fc64c07e", self.budget["source_baseline_sha"])

    def test_source_todo_section_exists(self):
        value = self.budget["source_todo_section"]
        path = value.split("#", 1)[0]
        self.assertTrue((ROOT / path).is_file(), path)
        self.assertIn("SQL_CONCURRENCY_TODO", path)
        self.assertIn("s-105", value)

    def test_command_baseline_matches_04(self):
        # .04 measured 3 provider commands for the original read and 8 + COMMIT
        # for SaveCell; the owner's draft counts both as 11 for one equivalent cell.
        commands = self.budget["baseline_commands"]
        self.assertEqual(3, commands["baseline_per_operation"])
        self.assertEqual(8, commands["save_cell_per_operation"])
        self.assertEqual(11, commands["equivalent_original_plus_write"])
        self.assertEqual(commands["baseline_per_operation"] + commands["save_cell_per_operation"],
                         commands["equivalent_original_plus_write"])
        self.assertEqual(1, commands["commit_per_operation"])

    def test_single_equivalent_target_follows_owner_draft(self):
        provider = self.budget["provider_commands"]
        self.assertEqual(11, provider["single_equivalent_max"])
        self.assertEqual(9, provider["single_equivalent_target"])
        self.assertLess(provider["single_equivalent_target"], provider["single_equivalent_max"])
        self.assertLessEqual(provider["single_equivalent_target"] / provider["single_equivalent_max"], 0.85)

    def test_atomic_group_matches_owner_draft(self):
        provider = self.budget["provider_commands"]
        self.assertEqual(6, provider["atomic_group_max"])
        self.assertEqual(32, provider["atomic_group_max_cells"])
        self.assertLessEqual(provider["atomic_group_max"],
                             self.budget["baseline_commands"]["save_cell_per_operation"])
        self.assertEqual(1.0, provider["no_regression_ratio_max"])
        self.assertEqual(0.50, provider["bulk_legacy_reduction_min_ratio"])

    def test_latency_bounds(self):
        latency = self.budget["latency_ms"]
        self.assertEqual(100, latency["ui_p95_max"])
        self.assertEqual(250, latency["ordinary_pause_max"])
        self.assertGreaterEqual(latency["ordinary_pause_max"], latency["ui_p95_max"])
        self.assertEqual(1.0, latency["single_p95_no_regression_ratio"])
        self.assertEqual(0.20, latency["paired_network_reduction_min_ratio"])

    def test_ratios_are_fractions(self):
        for value in (self.budget["provider_commands"]["no_regression_ratio_max"],
                      self.budget["provider_commands"]["bulk_legacy_reduction_min_ratio"],
                      self.budget["latency_ms"]["single_p95_no_regression_ratio"],
                      self.budget["latency_ms"]["paired_network_reduction_min_ratio"],
                      self.budget["allocations"]["managed_reduction_min_ratio"],
                      self.budget["allocations"]["no_increase_without_evidence_ratio"]):
            self.assertGreaterEqual(value, 0.0)
            self.assertLessEqual(value, 1.0)

    def test_concurrency_budget_forbids_false_conflicts(self):
        concurrency = self.budget["concurrency"]
        self.assertEqual(0, concurrency["independent_false_conflicts_max"])
        self.assertEqual(1, concurrency["same_cell_peer_rejections_expected"])
        self.assertTrue(concurrency["peer_commit_before_parent_release"])

    def test_repeatability_fixes_the_small_series_problem(self):
        # .04 used 6/12 iterations and nearest-rank p95 collapsed to max, so a real
        # budget comparison requires more samples and independent repetitions.
        repeat = self.budget["repeatability"]
        self.assertEqual(1, repeat["warmup_iterations"])
        self.assertGreaterEqual(repeat["measured_operations_min"], 30)
        self.assertGreaterEqual(repeat["repetitions"], 3)
        self.assertEqual("per_repeat_distribution", repeat["aggregate"])

    def test_load_matrix_covers_required_sizes_and_scenarios(self):
        load = self.budget["load"]
        counts = load["row_counts"]
        self.assertEqual(sorted(counts), counts)
        self.assertIn(100, counts)
        self.assertIn(2500, counts)
        self.assertEqual(10000, counts[-1])
        self.assertEqual(2, load["documents"])
        self.assertEqual(2500, load["rows_per_document"])
        self.assertGreaterEqual(load["ui_rows"], counts[-1])
        self.assertEqual([1, 2], load["clients"])
        self.assertEqual(["normal", "limited"], load["memory_modes"])
        for scenario in ("same_cell_conflict", "hundred_edits", "bulk", "refresh", "undo"):
            self.assertIn(scenario, load["scenarios"])
        for measurement in ("lock_waits", "network", "gc"):
            self.assertIn(measurement, load["separate_measurements"])


if __name__ == "__main__":
    unittest.main()
