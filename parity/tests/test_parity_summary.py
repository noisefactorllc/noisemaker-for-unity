import dataclasses
import importlib.machinery
import importlib.util
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "parity-summary"


class ParitySummaryTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue(SCRIPT.is_file(), "the executable parity entrypoint is missing")
        loader = importlib.machinery.SourceFileLoader("unity_parity_summary", str(SCRIPT))
        spec = importlib.util.spec_from_loader(loader.name, loader)
        self.summary = importlib.util.module_from_spec(spec)
        sys.modules[loader.name] = self.summary
        loader.exec_module(self.summary)

    def test_catalog_covers_each_declared_capture_protocol(self):
        cases = self.summary.catalog(ROOT)
        self.assertEqual(len(cases), 2547)
        self.assertEqual(len({case.id for case in cases}), 2547)
        self.assertIn("upstream/synth3d__cellularAutomata3d", {case.id for case in cases})
        self.assertIn("upstream-tiled/synth3d__cellularAutomata3d", {case.id for case in cases})
        by_id = {case.id: case for case in cases}
        for prefix in ("upstream", "upstream-tiled"):
            for name in ("render__renderCubemap3d", "render__renderCubemapSurface", "render__meshLoader", "synth__roll"):
                self.assertIn(f"{prefix}/{name}", by_id)
        self.assertEqual(by_id["points/points__flow"].protocol.frames, 60)
        self.assertEqual(by_id["param-sweep/points__flow__inputWeight__mid"].protocol.frames, 60)
        self.assertEqual(by_id["param-sweep/render__meshRender__wireframe__wireframe"].protocol.backend, "webgpu")
        self.assertEqual(by_id["param-sweep/filter__pinch__aspectLens__false"].protocol.full_width, 512)
        self.assertEqual(by_id["v104-tiled/mandala_tiled"].protocol.tile_x, 1536)
        self.assertEqual(by_id["v104-tiled/mandala_tiled"].tolerance, 0)
        self.assertEqual(by_id["tile-zoom-budget/zoomBudget"].protocol.size, 512)
        self.assertEqual(by_id["tile-glyph-cap/glyphMap"].protocol.render_scale, 32)
        self.assertTrue(by_id["render/render__meshRender"].protocol.mesh.endswith("sphere.obj"))

    def test_selection_rejects_unknown_duplicate_and_ambiguous_ids(self):
        cases = self.summary.catalog(ROOT)
        for requested in (["unknown"], ["root/blendMode", "root/blendMode"], ["points__flow"]):
            with self.subTest(requested=requested), self.assertRaises(ValueError):
                self.summary.select_cases(cases, requested)
        selected = self.summary.select_cases(cases, ["root/blendMode", "v104-tiled/mandala_tiled"])
        self.assertEqual([case.id for case in selected], ["root/blendMode", "v104-tiled/mandala_tiled"])
        self.assertEqual(len(self.summary.select_cases(cases, [])), 2547)

    def test_real_comparator_defers_bounded_near_until_visual_review(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, env):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            counts = self.summary.count_results(records)
            self.assertEqual(counts, dict(expected=3, executed=3, exact=1, strict=1,
                                          near=0, defer=1, skip=0, fail=0, missing=0))
            near = next(record for record in records if record["name"] == "near")
            self.assertEqual(near["metrics"]["max_abs_diff"], 2)
            self.assertEqual(near["bounds"]["max_abs_diff"], 2)
            self.assertEqual(near["visual_verdict"], "unreviewed")
            self.assertEqual(len(near["golden_sha256"]), 64)
            self.assertTrue(Path(near["candidate"]).is_file())
            self.assertTrue((work / "batch" / "report.json").is_file())
            self.assertTrue((work / "batch" / "commands.json").is_file())

    def test_visual_review_binds_source_authority_protocol_bounds_and_captures(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, env):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            near = next(record for record in records if record["name"] == "near")
            provenance = {"source": {"revision": "a" * 40, "tree_sha256": "b" * 64}, "authority": "c" * 40}
            verdict = {key: near[key] for key in ("protocol", "metrics", "bounds", "golden_sha256", "candidate_sha256")}
            verdict.update(verdict="same", reviewer="independent reviewer")
            receipt = {"schema_version": 1, **provenance, "cases": {"fixture/near": verdict}}
            reviewed = self.summary.apply_visual_review(records, receipt, provenance)
            self.assertEqual(self.summary.count_results(reviewed)["near"], 1)
            self.assertEqual(self.summary.count_results(reviewed)["defer"], 0)
            for field in ("protocol", "metrics", "bounds", "golden_sha256", "candidate_sha256"):
                invalid = json.loads(json.dumps(receipt))
                invalid["cases"]["fixture/near"][field] = "does not match"
                with self.subTest(field=field):
                    result = self.summary.apply_visual_review(records, invalid, provenance)
                    self.assertEqual(self.summary.count_results(result)["defer"], 1)
            for field in ("source", "authority"):
                invalid = {**receipt, field: "does not match"}
                with self.subTest(field=field), self.assertRaises(ValueError):
                    self.summary.apply_visual_review(records, invalid, provenance)

    def test_reviewed_capture_hashes_transfer_the_near_verdict(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, env):
                records = self.summary.run_batch(ROOT, cases, cases, work / "first")
            near = next(record for record in records if record["name"] == "near")
            self.assertEqual(near["status"], "defer")
            hashes = {"reviewed_golden_sha256": near["golden_sha256"],
                      "reviewed_candidate_sha256": near["candidate_sha256"]}
            protocol = {key: near["protocol"][key] for key in ("size", "time", "frames", "backend")}
            binding = {**hashes, "authority": self.summary.pinned_reference_sha(), "protocol": protocol,
                       "allowed_exceeded_pixels": near["metrics"]["exceeded_pixel_coordinates"]}
            policy = work / "exceptions.json"
            bound = {**json.loads(policy.read_text())["cases"]["near"], **binding}
            for label, recorded, expected in (
                    ("matching", {}, "near"),
                    ("stale", {"reviewed_golden_sha256": "0" * 64}, "defer"),
                    ("other-time", {"protocol": {**protocol, "time": protocol["time"] + 1}}, "defer"),
                    ("other-frames", {"protocol": {**protocol, "frames": protocol["frames"] + 1}}, "defer"),
                    ("other-authority", {"authority": "1" * 40}, "defer")):
                with self.subTest(label=label), patch.dict(os.environ, env):
                    policy.write_text(json.dumps({"schema_version": 1, "cases": {"near": {**bound, **recorded}}}))
                    batch = self.summary.run_batch(ROOT, cases, cases, work / label)
                    reviewed = next(record for record in batch if record["name"] == "near")
                    self.assertEqual(reviewed["status"], expected)
                    self.assertEqual(reviewed["visual_verdict"],
                                     "same" if expected == "near" else "unreviewed")
                    counts = self.summary.count_results(batch)
                    self.assertEqual(counts["defer"], 0 if expected == "near" else 1)
                    self.assertEqual(counts["near"], 1 if expected == "near" else 0)
            # The entry records only size, time, frames and backend, so every
            # other protocol field must keep its default for the verdict to hold.
            near_case = next(case for case in cases if case.name == "near")
            self.assertTrue(self.summary.reviewed_binding_holds(bound, near_case.protocol, binding["authority"]))
            for field, value in (("mesh", "sphere.obj"), ("tile_x", 256), ("full_width", 512), ("render_scale", 2)):
                with self.subTest(unrecorded=field):
                    self.assertFalse(self.summary.reviewed_binding_holds(
                        bound, dataclasses.replace(near_case.protocol, **{field: value}), binding["authority"]))

    def test_reviewed_binding_holds_records_extended_protocol_fields(self):
        base = {"size": 128, "time": 0.25, "frames": 8, "backend": "webgl2"}
        authority = "c" * 40
        protocol = self.summary.Protocol(size=128, mesh="/any/checkout/parity/programs/upstream-cases/cube.obj",
                                         tile_x=37, tile_y=23, full_width=256, full_height=256)
        binding = {**base, "mesh": "cube.obj", "tile_x": 37, "tile_y": 23,
                   "full_width": 256, "full_height": 256}
        bounds = {"authority": authority, "protocol": binding}
        self.assertTrue(self.summary.reviewed_binding_holds(bounds, protocol, authority))
        # A changed tile, mesh file or size breaks the binding.
        self.assertFalse(self.summary.reviewed_binding_holds(
            {**bounds, "protocol": {**binding, "tile_x": 38}}, protocol, authority))
        self.assertFalse(self.summary.reviewed_binding_holds(
            {**bounds, "protocol": {**binding, "mesh": "sphere.obj"}}, protocol, authority))
        self.assertFalse(self.summary.reviewed_binding_holds(
            {**bounds, "protocol": {**binding, "size": 256}}, protocol, authority))
        # Leaving out a non-default extended field breaks the binding.
        self.assertFalse(self.summary.reviewed_binding_holds(
            {**bounds, "protocol": dict(base)}, protocol, authority))
        # The mesh binds by file name, so another checkout path still holds.
        moved = dataclasses.replace(protocol, mesh="/other/place/upstream-cases/cube.obj")
        self.assertTrue(self.summary.reviewed_binding_holds(bounds, moved, authority))

    def test_import_budget_kills_a_slow_import_and_banks_the_library(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            env["NM_PARITY_IMPORT_BUDGET"] = "1"
            env["NM_TEST_IMPORT_HANG"] = "0"
            with patch.dict(os.environ, env):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            counts = self.summary.count_results(records)
            self.assertEqual(counts["executed"], 3)
            commands = json.loads((work / "batch" / "commands.json").read_text())
            imports = [c for c in commands if c["log"].startswith("unity-import")]
            self.assertGreaterEqual(len(imports), 2)
            self.assertEqual(imports[0]["exit_code"], 124)
            self.assertLess(imports[0]["seconds"], 5)
            self.assertEqual(imports[1]["exit_code"], 0)
            killed = (work / "batch" / "unity-import.log").read_text()
            self.assertIn("budget 1s elapsed", killed)

    def test_missing_render_and_failed_runner_cannot_pass(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            for mode, field in (("missing", "missing"), ("fail", "fail")):
                with self.subTest(mode=mode), patch.dict(os.environ, {**env, "NM_TEST_RENDER_MODE": mode}):
                    records = self.summary.run_batch(ROOT, cases, cases, work / mode)
                counts = self.summary.count_results(records)
                self.assertGreater(counts[field], 0)
                self.assertLess(counts["exact"] + counts["strict"] + counts["near"], 3)
                if mode == "missing":
                    self.assertEqual(counts["missing"], 1)

    def test_unity_uses_a_writable_gi_cache_inside_retained_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, env):
                self.summary.run_batch(ROOT, cases, cases, work / "batch")
            commands = json.loads((work / "batch/commands.json").read_text())
            self.assertTrue(all(isinstance(command["seconds"], (int, float)) and command["seconds"] >= 0
                                for command in commands))
            unity = next(command["argv"] for command in commands if "-nmManifest" in command["argv"])
            self.assertIn("-giCustomCacheLocation", unity)
            cache = Path(unity[unity.index("-giCustomCacheLocation") + 1])
            self.assertTrue(cache.is_absolute())
            self.assertTrue(cache.is_dir())
            self.assertEqual(cache.parent, (work / "batch").resolve())
            imports = [command for command in commands
                       if "-quit" in command["argv"] and "-nmManifest" not in command["argv"]]
            self.assertEqual(len(imports), 1)
            project = unity[unity.index("-projectPath") + 1]
            self.assertEqual(imports[0]["argv"][imports[0]["argv"].index("-projectPath") + 1], project)
            self.assertEqual(imports[0]["argv"][imports[0]["argv"].index("-giCustomCacheLocation") + 1],
                             unity[unity.index("-giCustomCacheLocation") + 1])
            self.assertTrue((work / "batch/unity-import.log").is_file())

    def test_dead_import_command_retries_within_the_bounded_attempt_count(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, {**env, "NM_TEST_IMPORT_FAILS": "1"}):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            self.assertEqual(self.summary.count_results(records),
                             dict(expected=3, executed=3, exact=1, strict=1,
                                  near=0, defer=1, skip=0, fail=0, missing=0))
            commands = json.loads((work / "batch/commands.json").read_text())
            imports = [command for command in commands
                       if "-quit" in command["argv"] and "-nmManifest" not in command["argv"]]
            self.assertEqual(len(imports), 2)
            self.assertEqual([command["exit_code"] for command in imports], [1, 0])
            project = imports[0]["argv"][imports[0]["argv"].index("-projectPath") + 1]
            cache = imports[0]["argv"][imports[0]["argv"].index("-giCustomCacheLocation") + 1]
            for attempt in imports:
                self.assertEqual(attempt["argv"][attempt["argv"].index("-projectPath") + 1], project)
                self.assertEqual(attempt["argv"][attempt["argv"].index("-giCustomCacheLocation") + 1], cache)

    def test_exhausted_import_attempts_fail_the_batch_without_a_render(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, {**env, "NM_TEST_IMPORT_FAILS": "99"}):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            counts = self.summary.count_results(records)
            self.assertEqual(counts["fail"], 3)
            self.assertEqual(counts["executed"], 0)
            commands = json.loads((work / "batch/commands.json").read_text())
            imports = [command for command in commands
                       if "-quit" in command["argv"] and "-nmManifest" not in command["argv"]]
            self.assertEqual(len(imports), self.summary.IMPORT_ATTEMPTS)
            self.assertTrue(all(command["exit_code"] == 1 for command in imports))
            self.assertFalse((work / "batch/unity.log").is_file())

    def test_import_phase_stops_at_its_total_time_budget(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            tuned = {**env, "NM_PARITY_IMPORT_BUDGET": "1", "NM_PARITY_IMPORT_PHASE_BUDGET": "2.5",
                     "NM_TEST_IMPORT_SLOW_FAIL": "1"}
            started = time.time()
            with patch.dict(os.environ, tuned):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            elapsed = time.time() - started
            counts = self.summary.count_results(records)
            self.assertEqual(counts["fail"], 3)
            self.assertEqual(counts["executed"], 0)
            commands = json.loads((work / "batch/commands.json").read_text())
            imports = [command for command in commands
                       if "-quit" in command["argv"] and "-nmManifest" not in command["argv"]]
            self.assertLessEqual(len(imports), 4)
            self.assertLessEqual(sum(command["seconds"] for command in imports), 4)
            self.assertLess(elapsed, 6)

    def test_gamma_runtime_warning_cannot_produce_a_pass(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, {**env, "NM_TEST_RENDER_MODE": "gamma"}):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            counts = self.summary.count_results(records)
            self.assertEqual(counts["fail"], 3)
            self.assertEqual(counts["executed"], 0)

    def test_project_capture_protocol_requires_linear_color(self):
        self.assertTrue(callable(getattr(self.summary, "validate_project", None)),
                        "Linear capture validation is missing")
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp)
            settings = project / "ProjectSettings/ProjectSettings.asset"
            settings.parent.mkdir()
            for text in ("", "  m_ActiveColorSpace: 0\n"):
                settings.write_text(text)
                with self.subTest(text=text), self.assertRaisesRegex(ValueError, "Linear"):
                    self.summary.validate_project(project)
            settings.write_text("  m_ActiveColorSpace: 1\n")
            self.summary.validate_project(project)

    def test_one_out_of_bound_case_does_not_erase_other_case_measurements(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            cases, env = self.render_fixture(work)
            with patch.dict(os.environ, {**env, "NM_TEST_RENDER_MODE": "out-of-bounds"}):
                records = self.summary.run_batch(ROOT, cases, cases, work / "batch")
            self.assertEqual(self.summary.count_results(records),
                             dict(expected=3, executed=3, exact=1, strict=1,
                                  near=0, defer=0, skip=0, fail=1, missing=0))

    def test_cli_failure_prints_the_requested_missing_count_on_its_last_line(self):
        env = dict(os.environ)
        # Reference, project and editor that cannot satisfy the run fail it
        # before any render, on every platform, so the requested cases stay
        # "missing" and provisioning stays out of the way.
        env["NM_REFERENCE_ROOT"] = tempfile.mkdtemp() + "/absent-reference"
        env["UNITY_PROJECT"] = tempfile.mkdtemp() + "/absent-project"
        env["UNITY"] = tempfile.mkdtemp() + "/absent-unity"
        result = subprocess.run([sys.executable, str(SCRIPT), "root/blendMode"],
                                env=env, text=True, capture_output=True)
        self.assertNotEqual(result.returncode, 0)
        last = result.stdout.splitlines()[-1]
        self.assertTrue(last.startswith("PARITY-SUMMARY "))
        self.assertEqual(json.loads(last.removeprefix("PARITY-SUMMARY ")),
                         dict(expected=1, executed=0, exact=0, strict=0,
                              near=0, defer=0, skip=0, fail=0, missing=1))

    def test_authority_case_changes_cannot_use_stale_port_fixtures(self):
        with tempfile.TemporaryDirectory() as tmp:
            root, ref = Path(tmp) / "port", Path(tmp) / "reference"
            original = ref / "shaders/effects/synth/noise/parity-case.json"
            original.parent.mkdir(parents=True)
            original.write_text(json.dumps({"dsl": "noise().write(o0)"}))
            root.mkdir()
            dsl = root / "noise.dsl"
            dsl.write_text("noise().write(o0)")
            cases = [self.summary.Case("upstream/synth__noise", "synth__noise", str(dsl),
                                       self.summary.Protocol(), 1, 0)]
            self.summary.validate_inputs(root, ref, cases)
            original.write_text(json.dumps({"dsl": "noise(seed: 2).write(o0)"}))
            with self.assertRaisesRegex(ValueError, "authority"):
                self.summary.validate_inputs(root, ref, cases)

    def test_authority_texture_inputs_must_match_the_port_fixture(self):
        with tempfile.TemporaryDirectory() as tmp:
            root, ref = Path(tmp) / "port", Path(tmp) / "reference"
            original = ref / "shaders/effects/synth/media/parity-case.json"
            original.parent.mkdir(parents=True)
            texture = {"effect": "synth/media", "uniform": "imageTex", "width": 1, "height": 1,
                       "data": [255, 0, 0, 255]}
            original.write_text(json.dumps({"dsl": "media().write(o0)", "textureInputs": [texture]}))
            root.mkdir()
            dsl = root / "synth__media.dsl"
            dsl.write_text("media().write(o0)")
            cases = [self.summary.Case("upstream/synth__media", "synth__media", str(dsl),
                                       self.summary.Protocol(), 1, 0)]
            with self.assertRaisesRegex(ValueError, "texture inputs"):
                self.summary.validate_inputs(root, ref, cases)
            (root / "synth__media.textures.json").write_text(json.dumps([texture]))
            self.summary.validate_inputs(root, ref, cases)
            original.write_text(json.dumps({"dsl": "media().write(o0)",
                                            "textureInputs": [dict(texture, data=[0, 0, 255, 255])]}))
            with self.assertRaisesRegex(ValueError, "texture inputs"):
                self.summary.validate_inputs(root, ref, cases)
            original.write_text(json.dumps({"dsl": "media().write(o0)"}))
            with self.assertRaisesRegex(ValueError, "texture inputs"):
                self.summary.validate_inputs(root, ref, cases)

    def test_package_mismatch_and_extra_shader_are_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "source"
            package = root / "unity/com.noisemaker.hlsl"
            embedded = Path(tmp) / "project/Packages/com.noisemaker.hlsl"
            package.mkdir(parents=True)
            embedded.mkdir(parents=True)
            (package / "shader.hlsl").write_text("current")
            (embedded / "shader.hlsl").write_text("old")
            with self.assertRaisesRegex(ValueError, "package"):
                self.summary.validate_package(root, embedded.parents[1])
            (embedded / "shader.hlsl").write_text("current")
            self.summary.validate_package(root, embedded.parents[1])
            (package / "Shaders").mkdir()
            (embedded / "Shaders.meta").write_text("generated metadata")
            self.summary.validate_package(root, embedded.parents[1])
            (embedded / "extra.hlsl").write_text("unexpected shader")
            with self.assertRaisesRegex(ValueError, "package"):
                self.summary.validate_package(root, embedded.parents[1])

    def test_authority_requires_the_pinned_clean_revision(self):
        with tempfile.TemporaryDirectory() as tmp:
            root, ref = Path(tmp) / "port", Path(tmp) / "reference"
            (root / "scripts").mkdir(parents=True)
            sha = "a" * 40
            (root / "scripts/test").write_text(f'REFERENCE_SHA="{sha}"\n')
            state = {"rev-parse": sha, "status": ""}
            with patch.object(self.summary, "git", side_effect=lambda _root, *args: state[args[0]]):
                self.assertEqual(self.summary.validate_authority(root, ref), sha)
                state["status"] = " M input"
                with self.assertRaisesRegex(ValueError, "clean"):
                    self.summary.validate_authority(root, ref)
                (root / "scripts/test").write_text('REFERENCE_SHA="' + "0" * 40 + '"\n')
                with self.assertRaisesRegex(ValueError, "pinned"):
                    self.summary.validate_authority(root, ref)

    def test_visual_review_rejects_ambiguous_duplicate_keys(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "review.json"
            for document in ('{"schema_version":1,"schema_version":1}',
                             '{"cases":{"fixture/near":{"verdict":"different","verdict":"same"}}}'):
                path.write_text(document)
                with self.subTest(document=document), self.assertRaisesRegex(ValueError, "duplicate"):
                    self.summary.load_visual_review(path)

    def test_source_digest_detects_changes_without_a_new_commit(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            path = root / "shader.hlsl"
            path.write_text("first source")
            with patch.object(self.summary.subprocess, "check_output", return_value=b"shader.hlsl\0"), \
                 patch.object(self.summary, "git", side_effect=lambda _root, *args: "a" * 40 if args[0] == "rev-parse" else ""):
                before = self.summary.source_identity(root)
                path.write_text("changed source")
                after = self.summary.source_identity(root)
            self.assertEqual(after["revision"], before["revision"])
            self.assertNotEqual(after["tree_sha256"], before["tree_sha256"])

    def test_provisioners_leave_explicit_environment_untouched(self):
        environ = {"NM_REFERENCE_ROOT": "/explicit/ref", "UNITY_PROJECT": "/explicit/project",
                   "UNITY": "/explicit/unity",
                   "PLAYWRIGHT_BROWSERS_PATH": "/explicit/browsers"}
        with patch.object(self.summary, "subprocess") as mocked, \
                patch.object(self.summary, "git", return_value="a" * 40), \
                patch.object(self.summary, "pinned_reference_sha", return_value="a" * 40):
            for name in ("provision_reference", "provision_project", "provision_unity",
                         "provision_browsers"):
                getattr(self.summary, name)(dict(environ))
            mocked.run.assert_not_called()
            mocked.check_output.assert_not_called()
        self.assertEqual(environ["NM_REFERENCE_ROOT"], "/explicit/ref")
        self.assertEqual(environ["UNITY_PROJECT"], "/explicit/project")
        self.assertEqual(environ["UNITY"], "/explicit/unity")
        self.assertEqual(environ["PLAYWRIGHT_BROWSERS_PATH"], "/explicit/browsers")

    def test_provision_browsers_points_at_an_installed_cache(self):
        with tempfile.TemporaryDirectory() as tmp:
            cache = Path(tmp) / "Library" / "Caches" / "ms-playwright"
            (cache / "chromium_headless_shell-1243").mkdir(parents=True)
            environ = {}
            self.summary.provision_browsers(environ, home=tmp)
            self.assertEqual(environ["PLAYWRIGHT_BROWSERS_PATH"], str(cache))

    def test_provision_reference_replaces_a_mismatched_explicit_reference(self):
        with tempfile.TemporaryDirectory() as tmp:
            absent = Path(tmp) / "absent-reference"
            environ = {"NM_PARITY_CACHE": str(Path(tmp) / "cache"),
                       "NM_REFERENCE_ROOT": str(absent)}
            with patch.object(self.summary, "git",
                              side_effect=subprocess.SubprocessError("not a repository")):
                self.summary.provision_reference(environ)
            self.assertEqual(environ["NM_REFERENCE_ROOT"], str(absent))
            self.assertFalse((Path(tmp) / "cache").exists())
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "marker.txt").write_text("oracle\n")
            subprocess.run(["git", "-C", str(origin), "add", "marker.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            pin = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            other = Path(tmp) / "other"
            other.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(other)], check=True)
            (other / "stale.txt").write_text("stale\n")
            subprocess.run(["git", "-C", str(other), "add", "stale.txt"], check=True)
            subprocess.run(["git", "-C", str(other), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "stale"], check=True)
            cache = Path(tmp) / "cache"
            environ = {"NM_PARITY_CACHE": str(cache), "NM_REFERENCE_ROOT": str(other)}
            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=pin):
                self.summary.provision_reference(environ)
            reference = Path(environ["NM_REFERENCE_ROOT"])
            self.assertNotEqual(reference, other)
            self.assertEqual(subprocess.run(["git", "-C", str(reference), "rev-parse", "HEAD"],
                                            stdout=subprocess.PIPE, check=True,
                                            text=True).stdout.strip(), pin)

    def test_provision_reference_uses_the_cached_pin_when_the_explicit_is_unusable(self):
        with tempfile.TemporaryDirectory() as tmp:
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "marker.txt").write_text("oracle\n")
            subprocess.run(["git", "-C", str(origin), "add", "marker.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            pin = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            cache = Path(tmp) / "cache"
            cached = cache / "noisemaker-for-unity-parity" / f"noisemaker-{pin}"
            cached.mkdir(parents=True)
            subprocess.run(["git", "clone", "-q", str(origin), str(cached)], check=True)
            # An explicit checkout that exists but cannot serve the pin (here a
            # plain directory) must not fail the run when the cache has the pin.
            explicit = Path(tmp) / "unreadable-reference"
            explicit.mkdir()
            environ = {"NM_PARITY_CACHE": str(cache), "NM_REFERENCE_ROOT": str(explicit)}
            with patch.object(self.summary, "REFERENCE_REPO", str(Path(tmp) / "unreachable")), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=pin):
                self.summary.provision_reference(environ)
            self.assertEqual(environ["NM_REFERENCE_ROOT"], str(cached))

    def test_provision_reference_replaces_from_the_explicit_objects_without_network(self):
        with tempfile.TemporaryDirectory() as tmp:
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "marker.txt").write_text("oracle\n")
            subprocess.run(["git", "-C", str(origin), "add", "marker.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            pin = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            (origin / "stale.txt").write_text("stale\n")
            subprocess.run(["git", "-C", str(origin), "add", "stale.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "stale"], check=True)
            explicit = Path(tmp) / "explicit"
            subprocess.run(["git", "clone", "-q", str(origin), str(explicit)], check=True)
            cache = Path(tmp) / "cache"
            environ = {"NM_PARITY_CACHE": str(cache), "NM_REFERENCE_ROOT": str(explicit)}
            with patch.object(self.summary, "REFERENCE_REPO", str(Path(tmp) / "unreachable")), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=pin):
                self.summary.provision_reference(environ)
            reference = Path(environ["NM_REFERENCE_ROOT"])
            self.assertNotEqual(reference, explicit)
            self.assertEqual(subprocess.run(["git", "-C", str(reference), "rev-parse", "HEAD"],
                                            stdout=subprocess.PIPE, check=True,
                                            text=True).stdout.strip(), pin)

    def test_provision_reference_fetches_the_pinned_sha(self):
        with tempfile.TemporaryDirectory() as tmp:
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "marker.txt").write_text("oracle\n")
            subprocess.run(["git", "-C", str(origin), "add", "marker.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            sha = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            cache = Path(tmp) / "cache"
            environ = {"NM_PARITY_CACHE": str(cache)}
            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=sha):
                self.summary.provision_reference(environ)
            reference = Path(environ["NM_REFERENCE_ROOT"])
            self.assertTrue((reference / ".git").is_dir())
            self.assertEqual(subprocess.run(["git", "-C", str(reference), "rev-parse", "HEAD"],
                                            stdout=subprocess.PIPE, check=True,
                                            text=True).stdout.strip(), sha)
            self.assertFalse(subprocess.run(["git", "-C", str(reference), "status", "--porcelain",
                                            "--untracked-files=all"], stdout=subprocess.PIPE,
                                           check=True, text=True).stdout.strip())
            calls = sorted(p.name for p in cache.iterdir())
            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=sha):
                self.summary.provision_reference(environ)
            self.assertEqual(environ["NM_REFERENCE_ROOT"], str(reference))
            self.assertEqual(sorted(p.name for p in cache.iterdir()), calls)

    def test_provision_reference_installs_the_reference_npm_dependencies(self):
        with tempfile.TemporaryDirectory() as tmp:
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "package.json").write_text('{"name": "oracle", "version": "1.0.0"}\n')
            subprocess.run(["git", "-C", str(origin), "add", "."], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            sha = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            fake_npm = Path(tmp) / "npm"
            fake_npm.write_text("#!/bin/sh\nmkdir -p node_modules\nexit 0\n")
            fake_npm.chmod(0o755)
            recorded = []
            real_run = subprocess.run

            def recording_run(argv, **kwargs):
                recorded.append((list(argv), kwargs.get("cwd")))
                return real_run(argv, **kwargs)

            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=sha), \
                    patch("shutil.which", return_value=str(fake_npm)), \
                    patch.object(self.summary.subprocess, "run", side_effect=recording_run):
                self.summary.provision_reference({"NM_PARITY_CACHE": str(Path(tmp) / "cache")})
            npm_calls = [(argv, cwd) for argv, cwd in recorded
                         if "ci" in argv and cwd is not None]
            self.assertEqual(len(npm_calls), 1)
            self.assertIn("--ignore-scripts", npm_calls[0][0])
            cache_reference = (Path(tmp) / "cache" / "noisemaker-for-unity-parity"
                               / f"noisemaker-{sha}")
            self.assertEqual(Path(npm_calls[0][1]), cache_reference)
            self.assertTrue((cache_reference / "node_modules").is_dir())

    def test_provision_reference_reuses_the_replaced_checkout_dependencies(self):
        lock = ('{"name": "oracle", "version": "1.0.0", "lockfileVersion": 3, '
                '"packages": {}}\n')
        with tempfile.TemporaryDirectory() as tmp:
            origin = Path(tmp) / "origin"
            origin.mkdir()
            subprocess.run(["git", "init", "-q", "-b", "main", str(origin)], check=True)
            (origin / "package.json").write_text('{"name": "oracle", "version": "1.0.0"}\n')
            (origin / "package-lock.json").write_text(lock)
            subprocess.run(["git", "-C", str(origin), "add", "."], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "pin"], check=True)
            sha = subprocess.run(["git", "-C", str(origin), "rev-parse", "HEAD"],
                                 stdout=subprocess.PIPE, check=True, text=True).stdout.strip()
            (origin / "stale.txt").write_text("stale\n")
            subprocess.run(["git", "-C", str(origin), "add", "stale.txt"], check=True)
            subprocess.run(["git", "-C", str(origin), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "stale"], check=True)
            explicit = Path(tmp) / "explicit"
            subprocess.run(["git", "clone", "-q", str(origin), str(explicit)], check=True)
            installed = explicit / "node_modules" / "harness"
            installed.mkdir(parents=True)
            (installed / "index.js").write_text("export {}\n")
            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=sha), \
                    patch("shutil.which", return_value=None):
                self.summary.provision_reference({"NM_PARITY_CACHE": str(Path(tmp) / "cache"),
                                                  "NM_REFERENCE_ROOT": str(explicit)})
            cache_reference = (Path(tmp) / "cache" / "noisemaker-for-unity-parity"
                               / f"noisemaker-{sha}")
            self.assertTrue((cache_reference / "node_modules" / "harness" / "index.js").is_file())
            changed = explicit / "package-lock.json"
            changed.write_text(lock.replace('"packages"', '"packages-v2"'))
            subprocess.run(["git", "-C", str(explicit), "add", "package-lock.json"], check=True)
            subprocess.run(["git", "-C", str(explicit), "-c", "user.email=t@t", "-c",
                            "user.name=t", "commit", "-q", "-m", "different lock"], check=True)
            with patch.object(self.summary, "REFERENCE_REPO", str(origin)), \
                    patch.object(self.summary, "pinned_reference_sha", return_value=sha), \
                    patch("shutil.which", return_value=None):
                with self.assertRaises(ValueError):
                    self.summary.provision_reference(
                        {"NM_PARITY_CACHE": str(Path(tmp) / "other-cache"),
                         "NM_REFERENCE_ROOT": str(explicit)})
            fresh = (Path(tmp) / "other-cache" / "noisemaker-for-unity-parity"
                     / f"noisemaker-{sha}")
            self.assertFalse((fresh / "node_modules").exists())

    def test_provision_project_generates_the_project_on_demand(self):
        with tempfile.TemporaryDirectory() as tmp:
            target = Path(tmp) / "project"
            environ = {}
            recorded = []
            with patch.object(self.summary.subprocess, "run",
                              side_effect=lambda argv, **kwargs: recorded.append(argv)
                              or subprocess.CompletedProcess(argv, 0)):
                self.summary.provision_project(environ, target)
            self.assertEqual(environ["UNITY_PROJECT"], str(target))
            self.assertTrue(recorded)
            argv = recorded[0]
            self.assertEqual(Path(argv[-1]), target)
            self.assertTrue(any(str(part).endswith("make-project.py") for part in argv))

    def test_provision_unity_picks_the_newest_installed_editor(self):
        with tempfile.TemporaryDirectory() as tmp:
            for version in ("6000.3.10f1", "6000.3.16f1"):
                editor = Path(tmp) / "Unity" / "Hub" / "Editor" / version / \
                    "Unity.app/Contents/MacOS" / "Unity"
                editor.parent.mkdir(parents=True)
                editor.write_text("#!/bin/sh\n")
            pattern = str(Path(tmp) / "Unity" / "Hub" / "Editor" / "*" /
                          "Unity.app/Contents/MacOS/Unity")
            environ = {}
            self.summary.provision_unity(environ, {sys.platform: [pattern]})
            self.assertIn("6000.3.16f1", environ["UNITY"])
            with self.assertRaises(ValueError):
                self.summary.provision_unity({}, {sys.platform: [str(Path(tmp) / "missing" / "*")]})

    def test_provision_interpreter_is_a_noop_when_numpy_is_importable(self):
        with patch.object(self.summary.os, "execv", side_effect=AssertionError("must not re-exec")):
            self.summary.provision_interpreter()

    def test_comparator_packages_follow_the_scripts_test_pins(self):
        text = (ROOT / "scripts/test").read_text()
        numpy_version = re.search(r'^NUMPY_VERSION="([^"]+)"', text, re.M).group(1)
        pillow_version = re.search(r'^PILLOW_VERSION="([^"]+)"', text, re.M).group(1)
        self.assertEqual(self.summary.pinned_comparator_packages(),
                         [f"numpy=={numpy_version}", f"pillow=={pillow_version}"])
        self.assertTrue(all("=" in package for package in self.summary.pinned_comparator_packages()))

    def test_candidate_interpreters_start_with_the_current_interpreter(self):
        candidates = self.summary.candidate_interpreters()
        self.assertEqual(candidates[0], sys.executable)
        self.assertEqual(len(candidates), len(set(candidates)))

    def test_venv_check_rejects_interpreters_without_the_pinned_versions(self):
        self.assertFalse(self.summary.venv_has_comparator_packages(
            sys.executable, ["numpy==0.0.0", "pillow==0.0.0"]))

    def test_provision_cdn_cache_fetches_the_reference_viewer_urls(self):
        with tempfile.TemporaryDirectory() as tmp:
            reference = Path(tmp) / "reference"
            (reference / "demo/shaders").mkdir(parents=True)
            (reference / "demo/js").mkdir(parents=True)
            (reference / "demo/shaders/index.html").write_text(
                '<link href="https://handfish.noisefactor.io/0/styles/index.css">\n'
                '<script src="https://handfish.noisefactor.io/0/handfish.esm.js"></script>\n')
            (reference / "demo/js/index.html").write_text(
                '<link href="https://handfish.noisefactor.io/0/styles/index.css">\n')
            fetched = []
            real_run = subprocess.run

            def recording_run(argv, **kwargs):
                fetched.append(list(argv))
                dest = Path(argv[argv.index("-o") + 1])
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(b'@import "./tokens.css";\n'
                                 if dest.name == "index.css" else b"bytes")
                return real_run(["true"], **kwargs)

            with patch.object(self.summary.subprocess, "run", side_effect=recording_run):
                self.summary.provision_cdn_cache(
                    {"NM_PARITY_CACHE": str(Path(tmp) / "cache")}, reference=reference)
            paths = sorted(argv[argv.index("-o") + 1] for argv in fetched)
            self.assertEqual(len(paths), 3)
            cache = Path(tmp) / "cache" / "noisemaker-for-unity-parity" / "cdn"
            self.assertTrue((cache / "0/styles/index.css").is_file())
            self.assertTrue((cache / "0/styles/tokens.css").is_file())
            self.assertTrue((cache / "0/handfish.esm.js").is_file())
            # A second pass reuses the stored bytes and fetches nothing.
            fetched.clear()
            with patch.object(self.summary.subprocess, "run", side_effect=recording_run):
                self.summary.provision_cdn_cache(
                    {"NM_PARITY_CACHE": str(Path(tmp) / "cache")}, reference=reference)
            self.assertEqual(fetched, [])

    def test_seed_cdn_cache_copies_the_persistent_cache_into_the_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            cache = Path(tmp) / "cache" / "noisemaker-for-unity-parity" / "cdn" / "0"
            cache.mkdir(parents=True)
            (cache / "styles.css").write_text("body {}\n")
            work = Path(tmp) / "work"
            work.mkdir()
            self.summary.seed_cdn_cache(work, {"NM_PARITY_CACHE": str(Path(tmp) / "cache")})
            self.assertEqual((work / "cdn-cache/0/styles.css").read_text(), "body {}\n")
            empty = Path(tmp) / "empty-work"
            empty.mkdir()
            self.summary.seed_cdn_cache(empty, {"NM_PARITY_CACHE": str(Path(tmp) / "absent")})
            self.assertFalse((empty / "cdn-cache").exists())

    def test_parity_cache_dir_defaults_to_a_persistent_tmp(self):
        self.assertEqual(self.summary.parity_cache_dir({"NM_PARITY_CACHE": "/cache-base"}),
                         Path("/cache-base/noisemaker-for-unity-parity"))
        self.assertTrue(str(self.summary.parity_cache_dir({})).startswith("/tmp/"))

    def test_provision_project_version_writes_the_editor_version(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp) / "project"
            (project / "ProjectSettings").mkdir(parents=True)
            real_run = subprocess.run

            def fake_run(argv, **kwargs):
                self.assertEqual(argv[1], "-version")
                return subprocess.CompletedProcess(argv, 0,
                                                   stdout="6000.3.16f1 (a56f230f6470)\n",
                                                   stderr="")

            with patch.object(self.summary.subprocess, "run", side_effect=fake_run):
                self.summary.provision_project_version(
                    {"UNITY": "/editors/Unity", "UNITY_PROJECT": str(project)})
            text = (project / "ProjectSettings/ProjectVersion.txt").read_text()
            self.assertEqual(text, "m_EditorVersion: 6000.3.16f1\n"
                                   "m_EditorVersionWithRevision: 6000.3.16f1 (a56f230f6470)\n")
            # An existing version file is Unity's own state: leave it alone.
            with patch.object(self.summary.subprocess, "run", side_effect=fake_run):
                self.summary.provision_project_version(
                    {"UNITY": "/editors/Unity", "UNITY_PROJECT": str(project)})
            self.assertEqual(text, (project / "ProjectSettings/ProjectVersion.txt").read_text())
            # Without an editor or a project there is nothing to mark.
            self.summary.provision_project_version({"UNITY": "/editors/Unity"})
            self.summary.provision_project_version({"UNITY_PROJECT": str(project)})

    def render_fixture(self, work):
        renderer = work / "renderer"
        renderer.write_text(f"#!{sys.executable}\n" + '''
import os
import sys
from pathlib import Path
from PIL import Image
args = sys.argv[1:]
if '-quit' in args and '-nmManifest' not in args and '-projectPath' in args:
    log = Path(args[args.index('-logFile') + 1])
    counter = log.parent / 'nm-import-count'
    n = int(counter.read_text()) if counter.exists() else 0
    counter.write_text(str(n + 1))
    hang = int(os.environ.get('NM_TEST_IMPORT_HANG', '0'))
    if os.environ.get('NM_TEST_IMPORT_SLOW_FAIL', '0') == '1':
        import time
        time.sleep(5)
        sys.exit(1)
    if n < int(os.environ.get('NM_TEST_IMPORT_FAILS', '0')):
        sys.exit(1)
    if n == hang:
        import time
        time.sleep(5)
    log.write_text('[NMParity] import ok\\n')
    sys.exit(0)
if '-nmManifest' in args:
    mode = os.environ.get('NM_TEST_RENDER_MODE', '')
    manifest = Path(args[args.index('-nmManifest') + 1])
    rows = manifest.read_text().splitlines()
    for row in rows:
        _, output = row.split('\\t')
        name = Path(output).stem
        if mode == 'missing' and name == 'near':
            continue
        delta = {'exact': 0, 'strict': 1, 'near': 2}[name]
        if mode == 'out-of-bounds' and name == 'near':
            delta = 3
        Image.new('RGBA', (8, 8), (100 + delta, 100, 100, 255)).save(output)
    warning = '[NMParity] Project color space is not Linear; parity requires Linear color.\\n' if mode == 'gamma' else ''
    Path(args[args.index('-logFile') + 1]).write_text(warning + f'[NMParity] dsl batch done: {len(rows)} ok, 0 fail\\n')
    sys.exit(1 if mode == 'fail' else 0)
manifest, out = Path(args[1]), Path(args[2])
for row in manifest.read_text().splitlines():
    name, _ = row.split('\\t')
    Image.new('RGBA', (8, 8), (100, 100, 100, 255)).save(out / (name + '.golden.png'))
''')
        renderer.chmod(0o755)
        policy = work / "exceptions.json"
        policy.write_text(json.dumps({"schema_version": 1, "cases": {"near": {
            "max_abs_diff": 2, "ssim_min": 0.99, "max_exceeded_pixels": 64,
            "max_exceeded_channels": 64}}}))
        cases = []
        for name in ("exact", "strict", "near"):
            dsl = work / f"{name}.dsl"
            dsl.write_text("search synth\nnoise().write(o0)\n")
            cases.append(self.summary.Case(f"fixture/{name}", name, str(dsl),
                                          self.summary.Protocol(size=8), 1, 0.99, str(policy)))
        return cases, {"NODE": str(renderer), "UNITY": str(renderer), "UNITY_PROJECT": str(work),
                       "PYTHON": sys.executable, "NM_TEST_RENDER_MODE": ""}


if __name__ == "__main__":
    unittest.main()
