import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "parity" / "graph-diff.py"


def run_diff(*args):
    return subprocess.run([sys.executable, str(SCRIPT), *map(str, args)],
                          text=True, capture_output=True, check=False)


def graph(prog_name="solid"):
    """A minimal normalized graph: stable nested ids, caller-variable program."""
    return {
        "id": "instance-hash",
        "source": "solid()",
        "renderSurface": "o0",
        "passes": [{"id": "pass-0", "progName": prog_name}],
    }


class GraphDiffBatchTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)

    def write_json(self, name, document):
        path = self.root / name
        path.write_text(json.dumps(document))
        return path

    def write_batch(self, lines, name="programs.tsv"):
        path = self.root / name
        path.write_text("\n".join(lines) + "\n")
        return path

    def test_empty_batch_is_a_configuration_error(self):
        batch = self.write_batch([])

        completed = run_diff("--batch", batch)

        self.assertEqual(completed.returncode, 2, completed.stdout + completed.stderr)
        self.assertIn("no program rows", completed.stderr)
        self.assertNotIn("graph parity:", completed.stdout)
        self.assertNotIn("Traceback", completed.stderr)

    def test_blank_only_batch_is_a_configuration_error(self):
        batch = self.write_batch(["", "   ", ""])

        completed = run_diff("--batch", batch)

        self.assertEqual(completed.returncode, 2, completed.stdout + completed.stderr)
        self.assertIn("no program rows", completed.stderr)

    def test_unreadable_batch_is_a_configuration_error(self):
        completed = run_diff("--batch", self.root / "absent.tsv")

        self.assertEqual(completed.returncode, 2, completed.stdout + completed.stderr)
        self.assertIn("cannot read batch file", completed.stderr)
        self.assertNotIn("Traceback", completed.stderr)

    def test_malformed_batch_rows_are_configuration_errors(self):
        ref = self.write_json("ref.json", graph())
        cand = self.write_json("cand.json", graph())
        rows = {
            "two fields": "\t".join([str(ref), str(cand)]),
            "four fields": "\t".join([str(ref), str(cand), "name", "extra"]),
            "blank name": "\t".join([str(ref), str(cand), " "]),
            "blank candidate": "\t".join([str(ref), " ", "name"]),
            "blank reference": "\t".join([" ", str(cand), "name"]),
        }

        for label, row in rows.items():
            with self.subTest(label=label):
                batch = self.write_batch([row], f"{label.replace(' ', '-')}.tsv")
                completed = run_diff("--batch", batch)
                self.assertEqual(completed.returncode, 2,
                                 completed.stdout + completed.stderr)
                self.assertIn("invalid batch row", completed.stderr)
                self.assertIn(":1:", completed.stderr)
                self.assertNotIn("Traceback", completed.stderr)

    def test_valid_batch_reports_every_program_and_writes_results(self):
        ref = self.write_json("ref.json", graph())
        cand = self.write_json("cand.json", graph())
        results = self.root / "results.tsv"
        batch = self.write_batch([
            "",
            "\t".join([str(ref), str(cand), "clean"]),
            "   ",
            "\t".join([str(ref), str(cand), "also-clean"]),
        ])

        completed = run_diff("--batch", batch, "--results", results)

        self.assertEqual(completed.returncode, 0, completed.stdout + completed.stderr)
        self.assertIn("graph parity: 2 graph-clean, 0 FAIL/missing, of 2 programs",
                      completed.stdout)
        # The per-instance top-level id and source stay ignored, as documented.
        self.assertNotIn("GRAPH FAIL", completed.stdout)
        self.assertEqual(results.read_text().splitlines(),
                         ["clean\tPASS\t", "also-clean\tPASS\t"])

    def test_batch_reports_a_structural_delta_and_a_missing_candidate(self):
        ref = self.write_json("ref.json", graph())
        wrong = self.write_json("wrong.json", graph("noise"))
        results = self.root / "results.tsv"
        batch = self.write_batch([
            "\t".join([str(ref), str(wrong), "delta"]),
            "\t".join([str(ref), str(self.root / "absent.json"), "absent"]),
        ])

        completed = run_diff("--batch", batch, "--results", results)

        self.assertEqual(completed.returncode, 1, completed.stdout + completed.stderr)
        self.assertIn("GRAPH FAIL delta", completed.stdout)
        self.assertIn("passes[0].progName: ref='solid' cand='noise'", completed.stdout)
        self.assertIn("graph parity: 0 graph-clean, 2 FAIL/missing, of 2 programs",
                      completed.stdout)
        statuses = [line.split("\t")[1] for line in results.read_text().splitlines()]
        self.assertEqual(statuses, ["FAIL", "MISSING"])


class GraphDiffSinglePairTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)

    def write_json(self, name, document):
        path = self.root / name
        path.write_text(json.dumps(document))
        return path

    def test_missing_candidate_argument_is_a_usage_error(self):
        ref = self.write_json("ref.json", graph())

        completed = run_diff(ref)

        self.assertEqual(completed.returncode, 2, completed.stdout + completed.stderr)
        self.assertIn("usage: graph-diff.py", completed.stderr)
        self.assertNotIn("Traceback", completed.stderr)

    def test_no_arguments_is_a_usage_error(self):
        completed = run_diff()

        self.assertEqual(completed.returncode, 2, completed.stdout + completed.stderr)
        self.assertIn("usage: graph-diff.py", completed.stderr)
        self.assertNotIn("Traceback", completed.stderr)

    def test_clean_and_dirty_pairs_keep_their_verdicts(self):
        ref = self.write_json("ref.json", graph())
        same = self.write_json("same.json", graph())
        wrong = self.write_json("wrong.json", graph("noise"))

        clean = run_diff(ref, same, "--name", "clean")
        self.assertEqual(clean.returncode, 0, clean.stdout + clean.stderr)
        self.assertIn("[PASS] clean: graph byte-clean (0 deltas)", clean.stdout)

        dirty = run_diff(ref, wrong, "--name", "dirty")
        self.assertEqual(dirty.returncode, 1, dirty.stdout + dirty.stderr)
        self.assertIn("[FAIL] dirty:", dirty.stdout)
        self.assertIn("passes[0].progName", dirty.stdout)


if __name__ == "__main__":
    unittest.main()
