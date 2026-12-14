"""Suite selection in scripts/test: sharding must apply without NM_CHANGED_FILES.

The engine-free entrypoint splits its five suites across NM_SHARD_COUNT
invocations unless NM_CHANGED_FILES narrows the set. When NM_CHANGED_FILES is
unset, the shard split is the only selection, so every shard must still run
its own subset instead of the whole suite set.
"""

import os
import re
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "test"

SUITES = ("node", "python", "contract", "graph", "sweep")
WANT_SUITE_RE = re.compile(r"^want_suite\(\) \{.*?^\}$", re.M | re.S)


def extract_want_suite():
    text = SCRIPT.read_text(encoding="utf-8")
    match = WANT_SUITE_RE.search(text)
    if match is None:
        raise AssertionError(f"scripts/test has no top-level want_suite() in {SCRIPT}")
    return match.group(0)


class ScriptsTestShardingTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue(SCRIPT.is_file(), "the engine-free test entrypoint scripts/test is missing")
        self.want_suite = extract_want_suite()

    def selected(self, shard_index=None, shard_count=None, changed_files=None):
        """Run want_suite for each suite and return the names it selects."""
        env = {k: v for k, v in os.environ.items() if not k.startswith("NM_")}
        env.pop("CHANGED_FILES", None)
        if shard_count is not None:
            env["NM_SHARD_COUNT"] = str(shard_count)
        if shard_index is not None:
            env["NM_SHARD_INDEX"] = str(shard_index)
        if changed_files is not None:
            env["NM_CHANGED_FILES"] = changed_files
        script = "\n".join((
            "set -euo pipefail",
            'CHANGED_FILES=""',
            'if [ -n "${NM_CHANGED_FILES:-}" ]; then',
            "  CHANGED_FILES=\"$(printf '%s\\n' \"$NM_CHANGED_FILES\" | sed '/^[[:space:]]*$/d')\"",
            "fi",
            self.want_suite,
            'for s in node python contract graph sweep; do',
            '  if want_suite "$s"; then printf "%s\\n" "$s"; fi',
            "done",
        ))
        run = subprocess.run(
            ["bash", "-c", script], env=env, capture_output=True, text=True, timeout=120
        )
        self.assertEqual(run.returncode, 0, run.stderr)
        return run.stdout.split()

    def test_unset_changed_files_still_shards(self):
        self.assertEqual(self.selected(shard_index=1, shard_count=2), ["python", "graph"])

    def test_unset_changed_files_other_shard_completes_the_set(self):
        self.assertEqual(self.selected(shard_index=0, shard_count=2), ["node", "contract", "sweep"])

    def test_unset_changed_files_without_sharding_runs_every_suite(self):
        self.assertEqual(self.selected(), list(SUITES))

    def test_changed_paths_still_filter_inside_a_shard(self):
        self.assertEqual(
            self.selected(changed_files="scripts/parity-summary", shard_index=1, shard_count=2),
            ["python"],
        )
        self.assertEqual(
            self.selected(changed_files="scripts/parity-summary", shard_index=0, shard_count=2),
            [],
        )
        self.assertEqual(
            self.selected(changed_files="unity/com.noisemaker.hlsl/Effects/Foo.cs", shard_index=0, shard_count=2),
            ["contract", "sweep"],
        )


if __name__ == "__main__":
    unittest.main()
