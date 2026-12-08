import copy
import importlib.machinery
import importlib.util
import json
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "parity" / "batch-compare.py"


def _load_script(path, name):
    loader = importlib.machinery.SourceFileLoader(name, str(path))
    spec = importlib.util.spec_from_loader(name, loader)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    loader.exec_module(module)
    return module


COMPARE = _load_script(SCRIPT, "parity_batch_compare_under_test")
REVIEWED_VERDICT_FIELDS = COMPARE.REVIEWED_VERDICT_FIELDS
REFERENCE_SHA = re.search(
    r"REFERENCE_SHA=\"([0-9a-f]{40})\"",
    (ROOT / "scripts" / "test").read_text(),
).group(1)

THREE_D_MANIFEST = ROOT / "parity" / "programs" / "3d-manifest.tsv"
THREE_D_EXCEPTIONS = ROOT / "parity" / "programs" / "3d-exceptions.json"
THREE_D_FIXTURES = {
    "filter3dFlow3d",
    "palette3d",
    "synth3dCell3d",
    "synth3dCellularAutomata3d",
    "synth3dFlythrough3d",
    "synth3dFractal3d",
    "synth3dNoise3d",
    "synth3dReactionDiffusion3d",
    "synth3dShape3d",
}
THREE_D_EXCEPTIONS_NAMES = {
    "synth3dCell3d",
    "synth3dFlythrough3d",
}
CLASSIC_MANIFEST = ROOT / "parity" / "programs" / "classic-manifest.tsv"
CLASSIC_EXCEPTIONS = ROOT / "parity" / "programs" / "classic-exceptions.json"
CLASSIC_FIXTURES = {
    "classicNoisedeck__bitEffects",
    "classicNoisedeck__caustic",
    "classicNoisedeck__cellNoise",
    "classicNoisedeck__coalesce",
    "classicNoisedeck__colorLab",
    "classicNoisedeck__composite",
    "classicNoisedeck__effects",
    "classicNoisedeck__effectsCgaOob",
    "classicNoisedeck__fractal",
    "classicNoisedeck__glitch",
    "classicNoisedeck__kaleido",
    "classicNoisedeck__kaleido__shadow_red",
    "classicNoisedeck__lensDistortion",
    "classicNoisedeck__moodscape",
    "classicNoisedeck__noise3d",
    "classicNoisedeck__shapeMixer",
    "classicNoisedeck__shapes",
    "classicNoisedeck__shapes3d",
    "classicNoisedeck__splat",
}
SYNTH_MANIFEST = ROOT / "parity" / "programs" / "synth-manifest.tsv"
SYNTH_EXCEPTIONS = ROOT / "parity" / "programs" / "synth-exceptions.json"
SYNTH_FIXTURES = {
    "synth__bitwise",
    "synth__cellularAutomata",
    "synth__curl",
    "synth__gabor",
    "synth__julia",
    "synth__mandelbrot",
    "synth__mnca",
    "synth__modPattern",
    "synth__navierStokes",
    "synth__newton",
    "synth__pattern",
    "synth__polygon",
    "synth__reactionDiffusion",
    "synth__roll",
    "synth__subdivide",
}
MIXER_MANIFEST = ROOT / "parity" / "programs" / "mixer-manifest.tsv"
MIXER_EXCEPTIONS = ROOT / "parity" / "programs" / "mixer-exceptions.json"
MIXER_FIXTURES = {
    "mixer__applyMode",
    "mixer__cellSplit",
    "mixer__centerMask",
    "mixer__channelCombine",
    "mixer__distortion",
    "mixer__focusBlur",
    "mixer__patternMix",
    "mixer__shadow",
    "mixer__shapeMask",
    "mixer__split",
    "mixer__thresholdMix",
    "mixer__uvRemap",
}

POINTS_MANIFEST = ROOT / "parity" / "programs" / "points-manifest.tsv"
POINTS_EXCEPTIONS = ROOT / "parity" / "programs" / "points-exceptions.json"
POINTS_FIXTURES = {
    "points__attractor",
    "points__buddhabrot",
    "points__dla",
    "points__flock",
    "points__flow",
    "points__hydraulic",
    "points__lenia",
    "points__life",
    "points__physarum",
    "points__physical",
}
POINTS_EXCEPTION_CASES = {
    "points__buddhabrot",
    "points__dla",
    "points__flock",
    "points__flow",
    "points__hydraulic",
    "points__lenia",
    "points__life",
    "points__physarum",
}

FILTER_MANIFEST = ROOT / "parity" / "programs" / "filter-manifest.tsv"
FILTER_EXCEPTIONS = ROOT / "parity" / "programs" / "filter-exceptions.json"
FILTER_FIXTURES = {
    "filter__bloom",
    "filter__bulge",
    "filter__celShading",
    "filter__channel",
    "filter__chroma",
    "filter__chromaticAberration",
    "filter__clouds",
    "filter__colorReplace",
    "filter__convolutionFeedback",
    "filter__corrupt",
    "filter__crt",
    "filter__degauss",
    "filter__deriv",
    "filter__feedback",
    "filter__fibers",
    "filter__flipMirror",
    "filter__fxaa",
    "filter__glowingEdge",
    "filter__glyphMap",
    "filter__grain",
    "filter__grime",
    "filter__historicPalette",
    "filter__lens",
    "filter__lensWarp",
    "filter__lightLeak",
    "filter__motionBlur",
    "filter__normalMap",
    "filter__normalize",
    "filter__octaveWarp",
    "filter__osd",
    "filter__outline",
    "filter__palette",
    "filter__pinch",
    "filter__pixelSort",
    "filter__pixels",
    "filter__polar",
    "filter__posterize",
    "filter__prismaticAberration",
    "filter__reindex",
    "filter__repeat",
    "filter__reverb",
    "filter__ridge",
    "filter__rotate",
    "filter__rotate__negative_mirror",
    "filter__rotate__negative_repeat",
    "filter__scale",
    "filter__scanlineError",
    "filter__scratches",
    "filter__scroll",
    "filter__seamless",
    "filter__sharpen",
    "filter__sine",
    "filter__skew",
    "filter__smooth",
    "filter__smoothstep",
    "filter__snow",
    "filter__sobel",
    "filter__spatter",
    "filter__spiral",
    "filter__spookyTicker",
    "filter__step",
    "filter__strayHair",
    "filter__temporalAberration",
    "filter__tetraColorArray",
    "filter__tetraCosine",
    "filter__threshold",
    "filter__tile",
    "filter__translate",
    "filter__tunnel",
    "filter__vaseline",
    "filter__vignette",
    "filter__warp",
    "filter__waves",
    "filter__wobble",
    "filter__wormhole",
    "filter__zoomBlur",
}
FILTER_EXCEPTION_CASES = {
    "filter__convolutionFeedback",
    "filter__crt",
    "filter__degauss",
    "filter__fibers",
    "filter__lensWarp",
    "filter__octaveWarp",
    "filter__reindex",
    "filter__rotate",
    "filter__scanlineError",
    "filter__scratches",
    "filter__spiral",
    "filter__step",
    "filter__strayHair",
    "filter__tunnel",
    "filter__wormhole",
}

RENDER_MANIFEST = ROOT / "parity" / "programs" / "render-manifest.tsv"
RENDER_MESH_MANIFEST = ROOT / "parity" / "programs" / "render-mesh-manifest.tsv"
RENDER_EXCEPTIONS = ROOT / "parity" / "programs" / "render-exceptions.json"
RENDER_FIXTURES = {
    "render__loopBegin",
    "render__loopEnd",
    "render__renderLit3d",
}
RENDER_MESH_FIXTURES = {
    "render__meshLoader",
    "render__meshRender",
}
RENDER_EXCEPTION_CASES = set()


def write_png(path, rgba, size=(16, 16), changed=None):
    image = Image.new("RGBA", size, rgba)
    if changed:
        for x, y, color in changed:
            image.putpixel((x, y), color)
    image.save(path)


def run_compare(gold, cand, report, *extra):
    completed = subprocess.run(
        [
            sys.executable,
            str(SCRIPT),
            str(gold),
            str(cand),
            "--out",
            str(report),
            "--tolerance",
            "1",
            "--ssim-min",
            "0.98",
            *extra,
        ],
        text=True,
        capture_output=True,
        check=False,
    )
    data = json.loads(report.read_text()) if report.exists() else None
    return completed, data


REVIEWED_BINDING = {
    "reviewed_golden_sha256": "a" * 64,
    "reviewed_candidate_sha256": "b" * 64,
    "protocol": {"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2"},
    "authority": "c" * 40,
}


def exception_document(case_name="sample", **overrides):
    bounds = {
        "max_abs_diff": 2,
        "ssim_min": 0.99,
        "max_exceeded_pixels": 1,
        "max_exceeded_channels": 1,
        "allowed_exceeded_pixels": [[3, 4]],
    }
    bounds.update(overrides)
    return {"schema_version": 1, "cases": {case_name: bounds}}


BINDING_FIELDS = {"reviewed_golden_sha256", "reviewed_candidate_sha256", "protocol", "authority"}
PIXEL_FIELDS = {"allowed_exceeded_pixels"}
PROTOCOL_BASE = {"size", "time", "frames", "backend"}
PROTOCOL_EXTENDED = {"mesh", "tile_x", "tile_y", "full_width", "full_height", "render_scale"}


def strip_recorded_bindings(policy):
    """Drop each recorded verdict's binding fields, including its pinned pixel
    set, so the bounds assertion below compares the measured bounds alone; the
    grader itself validates the bindings and exercises them end to end."""
    for bounds in policy["cases"].values():
        bound = "reviewed_golden_sha256" in bounds or "reviewed_candidate_sha256" in bounds
        for field in BINDING_FIELDS:
            bounds.pop(field, None)
        if bound:
            for field in PIXEL_FIELDS:
                bounds.pop(field, None)


def assert_recorded_bindings(test, policy):
    """A recorded verdict binds the repository's declared parity pin and carries the whole field set.

    Returns the names of the cases that carry a recorded verdict, so each
    policy test can pin that set exactly.
    """
    recorded = []
    for name, bounds in policy["cases"].items():
        if not ({"reviewed_golden_sha256", "reviewed_candidate_sha256"} & set(bounds)):
            continue
        required = set(REVIEWED_VERDICT_FIELDS)
        if "allowed_exceeded_pixels_ref" in bounds:
            required -= {"allowed_exceeded_pixels"}
            required |= {"allowed_exceeded_pixels_ref"}
        present = (BINDING_FIELDS & set(bounds)) | (PIXEL_FIELDS & set(bounds))
        test.assertEqual(required, present, name)
        test.assertEqual(REFERENCE_SHA, bounds["authority"], name)
        protocol = bounds["protocol"]
        test.assertTrue(PROTOCOL_BASE <= set(protocol) <= PROTOCOL_BASE | PROTOCOL_EXTENDED, name)
        recorded.append(name)
    return recorded


class BatchCompareContractTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        self.gold = self.root / "gold"
        self.cand = self.root / "cand"
        self.gold.mkdir()
        self.cand.mkdir()
        self.run_number = 0

    def tearDown(self):
        self.temporary_directory.cleanup()

    def write_pair(self, candidate_changes=None, golden_size=(16, 16), candidate_size=(16, 16)):
        write_png(
            self.gold / "sample.golden.png",
            (127, 127, 127, 255),
            size=golden_size,
        )
        write_png(
            self.cand / "sample.png",
            (127, 127, 127, 255),
            size=candidate_size,
            changed=candidate_changes,
        )

    def write_exception(self, document, name="exceptions.json"):
        path = self.root / name
        if isinstance(document, str):
            path.write_text(document)
        else:
            path.write_text(json.dumps(document))
        return path

    def write_manifest(self, lines):
        path = self.root / "manifest.tsv"
        path.write_text("\n".join(lines) + "\n")
        return path

    def compare(self, *extra):
        self.run_number += 1
        report = self.root / f"report-{self.run_number}.json"
        return run_compare(self.gold, self.cand, report, *extra)

    def assert_single_result(self, data, expected_class):
        self.assertIsNotNone(data)
        self.assertEqual(len(data["results"]), 1)
        self.assertEqual(data["results"][0]["cls"], expected_class)
        return data["results"][0]

    def test_within_tolerance_passes(self):
        self.write_pair([(3, 4, (128, 127, 127, 255))])

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "PASS")
        self.assertEqual(data["counts"], {"PASS": 1})

    def test_global_thresholds_require_finite_values_in_range(self):
        write_png(self.gold / "sample.golden.png", (0, 0, 0, 255))
        write_png(self.cand / "sample.png", (255, 255, 255, 255))
        invalid_values = {
            "--tolerance": ("nan", "inf", "-inf", "-1", "256"),
            "--ssim-min": ("nan", "inf", "-inf", "-0.01", "1.01"),
        }

        for option, values in invalid_values.items():
            for value in values:
                with self.subTest(option=option, value=value):
                    completed, data = self.compare(f"{option}={value}")
                    self.assertEqual(completed.returncode, 2, completed.stdout)
                    self.assertIsNone(data)
                    self.assertIn(option, completed.stderr)

        self.write_pair()
        for tolerance, ssim_min in ((0, 1), (255, 0)):
            with self.subTest(tolerance=tolerance, ssim_min=ssim_min):
                completed, data = self.compare(
                    f"--tolerance={tolerance}", f"--ssim-min={ssim_min}"
                )
                self.assertEqual(completed.returncode, 0, completed.stderr)
                self.assert_single_result(data, "PASS")

    def test_near_without_exception_fails(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        result = self.assert_single_result(data, "NEAR")
        self.assertEqual(result["exceeded_pixel_coordinates"], [[3, 4]])

    def test_fully_bounded_near_is_allowed(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(exception_document())

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "ALLOWED_NEAR")
        self.assertEqual(data["counts"], {"ALLOWED_NEAR": 1})

    def test_reviewed_near_verdict_needs_its_whole_binding(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        bound = self.write_exception(exception_document(**REVIEWED_BINDING), "bound.json")
        completed, data = self.compare("--exceptions", str(bound))
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "ALLOWED_NEAR")
        for field in sorted(REVIEWED_BINDING):
            with self.subTest(missing=field):
                document = exception_document(**REVIEWED_BINDING)
                document["cases"]["sample"].pop(field)
                path = self.write_exception(document, f"unbound-{field}.json")
                completed, data = self.compare("--exceptions", str(path))
                self.assertEqual(completed.returncode, 2)
                self.assertIsNone(data)
                self.assertIn("reviewed near verdict without", completed.stderr)
                self.assertIn(field, completed.stderr)

    def test_reviewed_near_verdict_records_extended_protocol_fields(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        binding = {**REVIEWED_BINDING,
                   "protocol": {**REVIEWED_BINDING["protocol"], "mesh": "cube.obj",
                                "tile_x": 37, "tile_y": 23,
                                "full_width": 256, "full_height": 256}}
        bound = self.write_exception(exception_document(**binding), "bound.json")
        completed, data = self.compare("--exceptions", str(bound))
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "ALLOWED_NEAR")

    def test_reviewed_near_verdict_can_reference_its_pixel_set(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        binding = {**REVIEWED_BINDING, "allowed_exceeded_pixels_ref": "sample.pixels.json"}
        document = exception_document(**binding)
        document["cases"]["sample"].pop("allowed_exceeded_pixels")
        self.write_exception(json.dumps([[3, 4]]), "sample.pixels.json")
        bound = self.write_exception(document, "bound.json")

        completed, data = self.compare("--exceptions", str(bound))

        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "ALLOWED_NEAR")

        # a companion that does not pin the observed set refuses the capture
        self.write_exception(json.dumps([[5, 6]]), "sample.pixels.json")
        completed, data = self.compare("--exceptions", str(bound))
        self.assert_single_result(data, "NEAR")

    def test_resolved_pixel_reference_round_trips_through_a_filtered_document(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        binding = {**REVIEWED_BINDING, "allowed_exceeded_pixels_ref": "sample.pixels.json"}
        document = exception_document(**binding)
        document["cases"]["sample"].pop("allowed_exceeded_pixels")
        self.write_exception(json.dumps([[3, 4]]), "sample.pixels.json")
        bound = self.write_exception(document, "bound.json")

        loaded = COMPARE.load_exceptions(bound, {"sample"}, 0.98)
        self.assertNotIn("allowed_exceeded_pixels_ref", loaded["sample"])

        filtered = self.root / "filtered.json"
        filtered.write_text(json.dumps({"schema_version": 1, "cases": loaded}))
        reloaded = COMPARE.load_exceptions(filtered, {"sample"}, 0.98)
        self.assertEqual(reloaded["sample"]["allowed_exceeded_pixels"], [[3, 4]])
        self.assertNotIn("allowed_exceeded_pixels_ref", reloaded["sample"])
        self.assertEqual(
            reloaded["sample"]["reviewed_golden_sha256"], binding["reviewed_golden_sha256"]
        )

        completed, data = self.compare("--exceptions", str(filtered))
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "ALLOWED_NEAR")

    def test_pixel_set_reference_is_validated(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        binding = {**REVIEWED_BINDING, "allowed_exceeded_pixels_ref": "missing.pixels.json"}
        document = exception_document(**binding)
        document["cases"]["sample"].pop("allowed_exceeded_pixels")
        bound = self.write_exception(document, "bound.json")

        completed, data = self.compare("--exceptions", str(bound))

        self.assertEqual(completed.returncode, 2)
        self.assertIsNone(data)
        self.assertIn("must name readable JSON", completed.stderr)

        # both forms together are a configuration error
        document["cases"]["sample"]["allowed_exceeded_pixels"] = [[3, 4]]
        both = self.write_exception(document, "both.json")
        completed, data = self.compare("--exceptions", str(both))
        self.assertEqual(completed.returncode, 2)
        self.assertIsNone(data)
        self.assertIn("must not carry both", completed.stderr)

        # a companion that is not a coordinate array is a configuration error
        broken = exception_document(**{**REVIEWED_BINDING, "allowed_exceeded_pixels_ref": "bad.pixels.json"})
        broken["cases"]["sample"].pop("allowed_exceeded_pixels")
        self.write_exception('{"nope": 1}', "bad.pixels.json")
        bad = self.write_exception(broken, "bad-bound.json")
        completed, data = self.compare("--exceptions", str(bad))
        self.assertEqual(completed.returncode, 2)
        self.assertIsNone(data)
        self.assertIn("must be an array", completed.stderr)

    def test_committed_reviewed_near_verdicts_carry_their_binding(self):
        loader = importlib.machinery.SourceFileLoader("unity_batch_compare", str(SCRIPT))
        module = importlib.util.module_from_spec(importlib.util.spec_from_loader(loader.name, loader))
        loader.exec_module(module)
        reviewed = 0
        for path in sorted((ROOT / "parity" / "programs").rglob("*exceptions*.json")):
            cases = json.loads(path.read_text())["cases"]
            if not any("reviewed_golden_sha256" in bounds or "reviewed_candidate_sha256" in bounds
                       for bounds in cases.values()):
                continue
            with self.subTest(path=path.relative_to(ROOT).as_posix()):
                validated = module.load_exceptions(path, set(cases), 0.0)
                reviewed += sum("reviewed_golden_sha256" in bounds for bounds in validated.values())
        self.assertGreater(reviewed, 0)

    def test_exception_rejects_duplicate_json_keys(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        bounds = json.dumps(exception_document()["cases"]["sample"])
        stricter = exception_document()["cases"]["sample"]
        stricter["max_abs_diff"] = 1
        stricter_bounds = json.dumps(stricter)
        documents = {
            "schema_version": (
                '{"schema_version":2,"schema_version":1,"cases":{"sample":' + bounds + '}}'
            ),
            "cases": (
                '{"schema_version":1,"cases":{"sample":' + stricter_bounds
                + '},"cases":{"sample":' + bounds + '}}'
            ),
            "sample": (
                '{"schema_version":1,"cases":{"sample":' + stricter_bounds
                + ',"sample":' + bounds + '}}'
            ),
            "max_abs_diff": (
                '{"schema_version":1,"cases":{"sample":'
                + bounds.replace('"max_abs_diff": 2', '"max_abs_diff": 1,"max_abs_diff": 2')
                + '}}'
            ),
        }

        for key, document in documents.items():
            with self.subTest(key=key):
                exceptions = self.write_exception(document)
                completed, data = self.compare("--exceptions", str(exceptions))
                self.assertEqual(completed.returncode, 2, completed.stdout)
                self.assertIsNone(data)
                self.assertIn("duplicate key", completed.stderr)
                self.assertIn(key, completed.stderr)

    def test_manifest_exact_fixture_set_passes(self):
        self.write_pair()
        manifest = self.write_manifest(["sample\tparity/programs/noise.dsl"])

        completed, data = self.compare("--manifest", str(manifest))

        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "PASS")

    def test_manifest_rejects_duplicate_fixture_name_or_path(self):
        self.write_pair()
        duplicate_manifests = {
            "name": [
                "sample\tparity/programs/noise.dsl",
                "sample\tparity/programs/solid.dsl",
            ],
            "path": [
                "sample\tparity/programs/noise.dsl",
                "other\tparity/programs/noise.dsl",
            ],
        }

        for label, lines in duplicate_manifests.items():
            with self.subTest(label=label):
                manifest = self.write_manifest(lines)
                completed, data = self.compare("--manifest", str(manifest))
                self.assertEqual(completed.returncode, 2)
                self.assertIsNone(data)
                self.assertIn(f"duplicate fixture {label}", completed.stderr)

    def test_manifest_rejects_non_tsv_or_missing_dsl_path(self):
        self.write_pair()
        invalid_manifests = {
            "tab separator": ["sample parity/programs/noise.dsl"],
            "missing DSL": ["sample\tparity/programs/does-not-exist.dsl"],
        }

        for label, lines in invalid_manifests.items():
            with self.subTest(label=label):
                manifest = self.write_manifest(lines)
                completed, data = self.compare("--manifest", str(manifest))
                self.assertEqual(completed.returncode, 2)
                self.assertIsNone(data)
                self.assertIn("invalid fixture manifest", completed.stderr)

    def test_manifest_rejects_missing_or_extra_fixture_images(self):
        self.write_pair()
        cases = {
            "missing golden": (
                ["sample\tparity/programs/noise.dsl", "other\tparity/programs/solid.dsl"],
                "missing golden fixtures: other",
            ),
            "missing candidate": (
                ["sample\tparity/programs/noise.dsl", "other\tparity/programs/solid.dsl"],
                "missing candidate fixtures: other",
            ),
            "extra golden": (
                ["other\tparity/programs/solid.dsl"],
                "unexpected golden fixtures: sample",
            ),
            "extra candidate": (
                ["other\tparity/programs/solid.dsl"],
                "unexpected candidate fixtures: sample",
            ),
        }

        for label, (lines, expected) in cases.items():
            with self.subTest(label=label):
                if label == "missing golden":
                    write_png(self.cand / "other.png", (127, 127, 127, 255))
                elif label == "missing candidate":
                    write_png(self.gold / "other.golden.png", (127, 127, 127, 255))
                manifest = self.write_manifest(lines)
                completed, data = self.compare("--manifest", str(manifest))
                self.assertEqual(completed.returncode, 2)
                self.assertIsNone(data)
                self.assertIn(expected, completed.stderr)
                for path in (
                    self.gold / "other.golden.png",
                    self.cand / "other.png",
                ):
                    path.unlink(missing_ok=True)

    def test_exception_rejects_max_diff_overrun(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(exception_document(max_abs_diff=1))

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_exception_rejects_ssim_floor_overrun(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(exception_document(ssim_min=1.0))

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_exception_rejects_mean_diff_overrun(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(
            exception_document(
                max_mean_abs_diff=0.001,
                mechanism="A verified deterministic floating-point boundary tie.",
            )
        )

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_exception_rejects_pixel_count_overrun(self):
        self.write_pair(
            [
                (3, 4, (129, 127, 127, 255)),
                (5, 6, (129, 127, 127, 255)),
            ]
        )
        exceptions = self.write_exception(
            exception_document(
                max_exceeded_pixels=1,
                max_exceeded_channels=2,
                allowed_exceeded_pixels=[[3, 4], [5, 6]],
            )
        )

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_exception_rejects_channel_count_overrun(self):
        self.write_pair([(3, 4, (129, 129, 127, 255))])
        exceptions = self.write_exception(exception_document(max_exceeded_channels=1))

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_exception_rejects_coordinate_change(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(
            exception_document(allowed_exceeded_pixels=[[4, 3]])
        )

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "NEAR")

    def test_fail_cannot_be_allowlisted(self):
        write_png(self.gold / "sample.golden.png", (0, 0, 0, 255))
        write_png(self.cand / "sample.png", (255, 255, 255, 255))
        exceptions = self.write_exception(
            exception_document(
                max_abs_diff=255,
                max_exceeded_pixels=256,
                max_exceeded_channels=768,
                allowed_exceeded_pixels=None,
            )
        )
        document = json.loads(exceptions.read_text())
        del document["cases"]["sample"]["allowed_exceeded_pixels"]
        exceptions.write_text(json.dumps(document))

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "FAIL")

    def test_missing_candidate_fails(self):
        write_png(self.gold / "sample.golden.png", (127, 127, 127, 255))

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "MISSING_CAND")

    def test_missing_golden_fails(self):
        write_png(self.cand / "sample.png", (127, 127, 127, 255))

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "MISSING_GOLD")

    def test_size_mismatch_fails(self):
        self.write_pair(candidate_size=(8, 8))

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "SIZE_MISMATCH")

    def test_empty_directories_fail(self):
        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        self.assertEqual(data["counts"], {})
        self.assertEqual(data["results"], [])
        self.assertEqual(data["unused_exceptions"], [])

    def test_invalid_exception_documents_are_configuration_errors(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        valid = exception_document()
        invalid_documents = [
            ("malformed JSON", "{"),
            ("root is not an object", []),
        ]

        def invalid(label, mutate):
            document = copy.deepcopy(valid)
            mutate(document)
            invalid_documents.append((label, document))

        invalid("unsupported schema version", lambda d: d.update(schema_version=2))
        invalid("boolean schema version", lambda d: d.update(schema_version=True))
        invalid("missing root key", lambda d: d.pop("cases"))
        invalid("extra root key", lambda d: d.update(extra=True))
        invalid(
            "reviewed verdict without pinned pixels",
            lambda d: d["cases"]["sample"].update(
                reviewed_golden_sha256="a" * 64,
                reviewed_candidate_sha256="b" * 64,
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2"},
                authority="c" * 64,
                allowed_exceeded_pixels=[],
            ),
        )
        invalid("cases is not an object", lambda d: d.update(cases=[]))
        invalid("empty case name", lambda d: d.update(cases={"": d["cases"]["sample"]}))
        invalid("case is not an object", lambda d: d.update(cases={"sample": []}))
        invalid(
            "missing case field",
            lambda d: d["cases"]["sample"].pop("max_abs_diff"),
        )
        invalid("extra case field", lambda d: d["cases"]["sample"].update(extra=1))
        for field in (
            "max_abs_diff",
            "ssim_min",
            "max_exceeded_pixels",
            "max_exceeded_channels",
        ):
            invalid(
                f"boolean {field}",
                lambda d, field=field: d["cases"]["sample"].update({field: True}),
            )
        invalid(
            "negative max diff",
            lambda d: d["cases"]["sample"].update(max_abs_diff=-1),
        )
        invalid(
            "max diff above byte range",
            lambda d: d["cases"]["sample"].update(max_abs_diff=256),
        )
        invalid(
            "non-finite max diff",
            lambda d: d["cases"]["sample"].update(max_abs_diff=float("inf")),
        )
        invalid(
            "non-numeric max diff",
            lambda d: d["cases"]["sample"].update(max_abs_diff="2"),
        )
        invalid(
            "negative mean diff",
            lambda d: d["cases"]["sample"].update(max_mean_abs_diff=-0.1),
        )
        invalid(
            "empty mechanism",
            lambda d: d["cases"]["sample"].update(mechanism=""),
        )
        invalid(
            "negative ssim",
            lambda d: d["cases"]["sample"].update(ssim_min=-0.1),
        )
        invalid(
            "ssim above one",
            lambda d: d["cases"]["sample"].update(ssim_min=1.1),
        )
        invalid(
            "ssim below global threshold",
            lambda d: d["cases"]["sample"].update(ssim_min=0.97),
        )
        invalid(
            "fractional pixel count",
            lambda d: d["cases"]["sample"].update(max_exceeded_pixels=1.5),
        )
        invalid(
            "negative channel count",
            lambda d: d["cases"]["sample"].update(max_exceeded_channels=-1),
        )
        invalid(
            "coordinates not an array",
            lambda d: d["cases"]["sample"].update(allowed_exceeded_pixels={}),
        )
        invalid(
            "coordinate wrong length",
            lambda d: d["cases"]["sample"].update(allowed_exceeded_pixels=[[3]]),
        )
        invalid(
            "coordinate bool",
            lambda d: d["cases"]["sample"].update(allowed_exceeded_pixels=[[True, 4]]),
        )
        invalid(
            "coordinate negative",
            lambda d: d["cases"]["sample"].update(allowed_exceeded_pixels=[[-1, 4]]),
        )
        invalid(
            "duplicate coordinates",
            lambda d: d["cases"]["sample"].update(
                allowed_exceeded_pixels=[[3, 4], [3, 4]]
            ),
        )
        invalid(
            "protocol missing backend",
            lambda d: d["cases"]["sample"].update(protocol={"size": 16, "time": 0.25, "frames": 1}),
        )
        invalid(
            "protocol extra field",
            lambda d: d["cases"]["sample"].update(
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2", "pixels": 1}),
        )
        invalid(
            "protocol empty mesh",
            lambda d: d["cases"]["sample"].update(
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2", "mesh": ""}),
        )
        invalid(
            "protocol negative tile",
            lambda d: d["cases"]["sample"].update(
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2", "tile_x": -1}),
        )
        invalid(
            "protocol fractional full width",
            lambda d: d["cases"]["sample"].update(
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2", "full_width": 1.5}),
        )
        invalid(
            "protocol zero render scale",
            lambda d: d["cases"]["sample"].update(
                protocol={"size": 16, "time": 0.25, "frames": 1, "backend": "webgl2", "render_scale": 0}),
        )

        for index, (label, document) in enumerate(invalid_documents):
            with self.subTest(label=label):
                path = self.write_exception(document, f"invalid-{index}.json")
                completed, data = self.compare("--exceptions", str(path))
                self.assertEqual(completed.returncode, 2)
                self.assertIsNone(data)
                self.assertIn("invalid exceptions document", completed.stderr)

    def test_unknown_exception_case_is_configuration_error(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])
        exceptions = self.write_exception(exception_document(case_name="typo"))

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 2)
        self.assertIsNone(data)
        self.assertIn("unknown exception case", completed.stderr)

    def test_passing_allowlisted_case_is_reported_unused(self):
        self.write_pair()
        exceptions = self.write_exception(exception_document())

        completed, data = self.compare("--exceptions", str(exceptions))

        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assert_single_result(data, "PASS")
        self.assertEqual(data["unused_exceptions"], ["sample"])
        self.assertIn("unused exception: sample", completed.stdout)

    def test_manifest_mode_rejects_unused_exception(self):
        self.write_pair()
        manifest = self.write_manifest(["sample\tparity/programs/noise.dsl"])
        exceptions = self.write_exception(exception_document())

        completed, data = self.compare(
            "--manifest", str(manifest), "--exceptions", str(exceptions)
        )

        self.assertEqual(completed.returncode, 1)
        self.assert_single_result(data, "PASS")
        self.assertEqual(data["unused_exceptions"], ["sample"])

    def test_report_contains_raw_exceeded_metrics_and_counts(self):
        self.write_pair([(3, 4, (129, 127, 127, 255))])

        completed, data = self.compare()

        self.assertEqual(completed.returncode, 1)
        self.assertEqual(set(data), {"counts", "results", "unused_exceptions"})
        self.assertEqual(data["counts"], {"NEAR": 1})
        result = data["results"][0]
        self.assertEqual(result["max_abs_diff"], 2.0)
        self.assertEqual(result["mean_abs_diff"], 2.0 / (16 * 16 * 4))
        self.assertEqual(result["exceeded_pixels"], 1)
        self.assertEqual(result["exceeded_channels"], 1)
        self.assertEqual(result["exceeded_pixel_coordinates"], [[3, 4]])
        self.assertNotEqual(result["ssim"], round(result["ssim"], 5))


class Repository3dPolicyContractTests(unittest.TestCase):
    def test_single_and_batch_exporters_use_the_full_clean_start_protocol(self):
        single = (ROOT / "parity" / "export-and-render.mjs").read_text()
        batch = (ROOT / "parity" / "batch-golden.mjs").read_text()

        for source in (single, batch):
            self.assertIn("p.graph.id !== base && p.isCompiling === false", source)
            self.assertIn("}, baselineId, { timeout: STATUS_TIMEOUT })", source)
            self.assertIn("for (const texId of backend.textures.keys())", source)
            self.assertIn("backend.clearTexture(texId)", source)
            self.assertIn("surface.read = readId", source)
            self.assertIn("surface.write = writeId", source)
            self.assertIn("p.frameIndex = 0", source)
            self.assertIn("p.lastTime = 0", source)
            self.assertLess(
                source.index("if (window.__noisemakerSetPausedTime)"),
                source.index("p.lastTime = 0"),
            )

    def test_repository_exposes_an_executable_3d_gate(self):
        gate = ROOT / "parity" / "3d-verify.sh"

        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "3d-manifest.tsv",
            "3d-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_3d_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split()
            for line in THREE_D_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 9)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, THREE_D_FIXTURES)
        self.assertEqual(
            {Path(parts[1]).stem for parts in manifest_lines}, THREE_D_FIXTURES
        )
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(THREE_D_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "synth3dFlythrough3d",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
                "synth3dFlythrough3d": {
                    "max_abs_diff": 189,
                    "max_mean_abs_diff": 0.581727,
                    "ssim_min": 0.993903,
                    "max_exceeded_pixels": 4695,
                    "max_exceeded_channels": 9851,
                    "mechanism": "Collision-avoidance camera-origin amplification of float32 transcendental and distance-estimator gradient drift; only 62 foreground-mask pixels flip.",
                },
            },
            policy["cases"],
        )

    def test_repository_3d_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in THREE_D_FIXTURES:
                changed = None
                if name == "synth3dFlythrough3d":
                    changed = [(0, 0, (130, 127, 127, 255))]
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--manifest",
                str(THREE_D_MANIFEST),
                "--exceptions",
                str(THREE_D_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertEqual({"PASS": 8, "ALLOWED_NEAR": 1}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositoryClassicPolicyContractTests(unittest.TestCase):
    def test_repository_exposes_an_executable_classic_gate(self):
        gate = ROOT / "parity" / "classic-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "classic-manifest.tsv",
            "classic-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_classic_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split("\t")
            for line in CLASSIC_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 19)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, CLASSIC_FIXTURES)
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(CLASSIC_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "classicNoisedeck__fractal",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
                "classicNoisedeck__fractal": {
                    "max_abs_diff": 148,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 31,
                    "max_exceeded_channels": 93,
                    "mechanism": "Complex-plane escape boundary iteration threshold tie (transcendental float32 precision).",
                },
            },
            policy["cases"],
        )

    def test_repository_classic_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in CLASSIC_FIXTURES:
                changed = None
                if name == "classicNoisedeck__fractal":
                    changed = [(0, 0, (130, 127, 127, 255))]
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--manifest",
                str(CLASSIC_MANIFEST),
                "--exceptions",
                str(CLASSIC_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"ALLOWED_NEAR": 1, "PASS": 18}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositorySynthPolicyContractTests(unittest.TestCase):
    def test_repository_exposes_an_executable_synth_gate(self):
        gate = ROOT / "parity" / "synth-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "synth-manifest.tsv",
            "synth-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_synth_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split("\t")
            for line in SYNTH_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 15)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, SYNTH_FIXTURES)
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(SYNTH_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "synth__newton",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
            "synth__newton": {
                    "max_abs_diff": 252,
                    "max_mean_abs_diff": 0.11,
                    "ssim_min": 0.92,
                    "max_exceeded_pixels": 127,
                    "max_exceeded_channels": 381,
                    "mechanism": "Iterative root-basin boundary classification is chaotic under cross-backend floating-point rounding at basin fractal boundaries.",
                },
            },
            policy["cases"],
        )

    def test_repository_synth_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in SYNTH_FIXTURES:
                changed = None
                if name == "synth__newton":
                    changed = [(2, 2, (130, 127, 127, 255))]
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--manifest",
                str(SYNTH_MANIFEST),
                "--exceptions",
                str(SYNTH_EXCEPTIONS),
                "--ssim-min",
                "0.92",
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"ALLOWED_NEAR": 1, "PASS": 14}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositoryMixerPolicyContractTests(unittest.TestCase):
    def test_repository_exposes_an_executable_mixer_gate(self):
        gate = ROOT / "parity" / "mixer-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "mixer-manifest.tsv",
            "mixer-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_mixer_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split("\t")
            for line in MIXER_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 12)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, MIXER_FIXTURES)
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(MIXER_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "mixer__distortion",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
                "mixer__distortion": {
                    "max_abs_diff": 26,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 11,
                    "max_exceeded_channels": 27,
                    "mechanism": "Sparse bilinear displacement UV tie at Voronoi cell boundary pixels.",
                },
            },
            policy["cases"],
        )

    def test_repository_mixer_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in MIXER_FIXTURES:
                changed = None
                if name == "mixer__distortion":
                    changed = [(0, 0, (130, 127, 127, 255))]
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--manifest",
                str(MIXER_MANIFEST),
                "--exceptions",
                str(MIXER_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"ALLOWED_NEAR": 1, "PASS": 11}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositoryPointsPolicyContractTests(unittest.TestCase):
    def test_repository_exposes_an_executable_points_gate(self):
        gate = ROOT / "parity" / "points-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "points-manifest.tsv",
            "points-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--frames 60",
            "-nmFrames 60",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_points_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split("\t")
            for line in POINTS_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 10)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, POINTS_FIXTURES)
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(POINTS_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "points__buddhabrot",
                "points__dla",
                "points__flock",
                "points__flow",
                "points__hydraulic",
                "points__lenia",
                "points__life",
                "points__physarum",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
                "points__buddhabrot": {
                    "max_abs_diff": 73,
                    "max_mean_abs_diff": 0.15,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 621,
                    "max_exceeded_channels": 1863,
                    "mechanism": "Transcendental complex orbit trajectory ties in Mandelbrot escape trajectory point scatter.",
                },
                "points__dla": {
                    "max_abs_diff": 2,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 1,
                    "max_exceeded_channels": 3,
                    "mechanism": "Single-pixel boundary collision rounding tie in diffusion-limited aggregation lattice.",
                },
                "points__flock": {
                    "max_abs_diff": 253,
                    "max_mean_abs_diff": 41.1706,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 45041,
                    "max_exceeded_channels": 135000,
                    "mechanism": "Boids flocking spatial grid-cell neighbor partition sensitivity; particles form identical flock density (mean 99.3 vs 98.1) with chaotic individual agent trajectories.",
                },
                "points__flow": {
                    "max_abs_diff": 105,
                    "max_mean_abs_diff": 0.002,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 3,
                    "max_exceeded_channels": 9,
                    "mechanism": "Sparse vector field bilinear advection boundary tie at 3 particles.",
                },
                "points__hydraulic": {
                    "max_abs_diff": 186,
                    "max_mean_abs_diff": 0.05,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 150,
                    "max_exceeded_channels": 345,
                    "mechanism": "Hydraulic erosion droplet trajectory float32 integration tie.",
                },
                "points__lenia": {
                    "max_abs_diff": 253,
                    "max_mean_abs_diff": 15.0,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 14000,
                    "max_exceeded_channels": 42000,
                    "mechanism": "Particle Lenia continuous CA convolution energy gradient descent sensitivity; macro-structure and mean density match (mean 32.6 vs 31.3).",
                },
                "points__life": {
                    "max_abs_diff": 249,
                    "max_mean_abs_diff": 0.85,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 1424,
                    "max_exceeded_channels": 4272,
                    "mechanism": "Conway continuous particle life neighborhood count quantization ties.",
                },
                "points__physarum": {
                    "max_abs_diff": 252,
                    "max_mean_abs_diff": 36.0,
                    "ssim_min": 0.50,
                    "max_exceeded_pixels": 39000,
                    "max_exceeded_channels": 117000,
                    "mechanism": "Slime mold agent sensor steering positive feedback sensitivity; identical slime trail network convergence and mean brightness (mean 89.0 vs 87.7).",
                },
            },
            policy["cases"],
        )

    def test_repository_points_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in POINTS_FIXTURES:
                # attractor/physical are byte-exact strict PASSes; the other eight
                # carry a single mad=2 pixel so every exception is exercised once
                # (above the tol-1 PASS bound, inside each measured policy). Cases
                # with allowed_exceeded_pixels pin the diff to their exact
                # coordinate; the recorded verdicts refuse every other capture.
                pinned = {
                    "points__dla": (189, 232),
                }
                if name in pinned:
                    x, y = pinned[name]
                    changed = [(x, y, (129, 127, 127, 255))]
                elif name in POINTS_EXCEPTION_CASES:
                    changed = [(0, 0, (129, 127, 127, 255))]
                else:
                    changed = None
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--ssim-min",
                "0.50",
                "--manifest",
                str(POINTS_MANIFEST),
                "--exceptions",
                str(POINTS_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"ALLOWED_NEAR": 8, "PASS": 2}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositoryFilterPolicyContractTests(unittest.TestCase):
    def test_repository_exposes_an_executable_filter_gate(self):
        gate = ROOT / "parity" / "filter-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "filter-manifest.tsv",
            "filter-exceptions.json",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_filter_manifest_and_policy_are_exact(self):
        manifest_lines = [
            line.split("\t")
            for line in FILTER_MANIFEST.read_text().splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(len(manifest_lines), 76)
        self.assertTrue(all(len(parts) == 2 for parts in manifest_lines))
        self.assertEqual({parts[0] for parts in manifest_lines}, FILTER_FIXTURES)
        self.assertTrue(all((ROOT / parts[1]).is_file() for parts in manifest_lines))

        policy = json.loads(FILTER_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(set(policy["cases"]), FILTER_EXCEPTION_CASES)
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(
            [
                "filter__convolutionFeedback",
                "filter__crt",
                "filter__degauss",
                "filter__fibers",
                "filter__lensWarp",
                "filter__octaveWarp",
                "filter__reindex",
                "filter__rotate",
                "filter__scanlineError",
                "filter__scratches",
                "filter__spiral",
                "filter__step",
                "filter__strayHair",
                "filter__tunnel",
                "filter__wormhole",
            ],
            assert_recorded_bindings(self, policy),
        )
        strip_recorded_bindings(policy)
        self.assertEqual(
            {
                "filter__convolutionFeedback": {
                    "max_abs_diff": 8,
                    "max_mean_abs_diff": 0.02,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 770,
                    "max_exceeded_channels": 776,
                    "mechanism": "Iterative kernel convolution feedback accumulation; float32 accumulation drift on sparse high-gradient edges (770 of 65536 pixels, 1.2%).",
                },
                "filter__crt": {
                    "max_abs_diff": 24,
                    "max_mean_abs_diff": 0.03,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 812,
                    "max_exceeded_channels": 991,
                    "mechanism": "Scanline/phosphor-mask color math boundary ties at beam-intensity transitions (812 sparse pixels along mask rows).",
                },
                "filter__degauss": {
                    "max_abs_diff": 8,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 175,
                    "max_exceeded_channels": 175,
                    "mechanism": "Barrel-warp bilinear resample UV boundary ties at high-curvature pixels (175 single-channel flips).",
                },
                "filter__fibers": {
                    "max_abs_diff": 18.0,
                    "max_mean_abs_diff": 0.3702735900878906,
                    "ssim_min": 0.9984417898,
                    "max_exceeded_pixels": 12182,
                    "max_exceeded_channels": 24006,
                    "mechanism": "Identical seeded worm paths; CPU round-stroke coverage and premultiplied byte compositing differ from software Canvas.",
                },
                "filter__scratches": {
                    "max_abs_diff": 16.0,
                    "max_mean_abs_diff": 0.062290191650390625,
                    "ssim_min": 0.9992522108,
                    "max_exceeded_pixels": 1552,
                    "max_exceeded_channels": 4656,
                    "mechanism": "CPU hairline coverage and accumulated premultiplied byte blending differ from software Canvas.",
                },
                "filter__strayHair": {
                    "max_abs_diff": 4.0,
                    "max_mean_abs_diff": 0.000583648681640625,
                    "ssim_min": 0.9999819221,
                    "max_exceeded_pixels": 28,
                    "max_exceeded_channels": 48,
                    "mechanism": "Skia software Canvas2D stroke coverage and Unity CPU supersampled capsule rasterization differ at anti-aliased edge pixels.",
                },
                "filter__lensWarp": {
                    "max_abs_diff": 3,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 1,
                    "max_exceeded_channels": 3,
                    "mechanism": "Lens displacement UV bilinear tie at exactly one high-distortion pixel [178, 225].",
                },
                "filter__octaveWarp": {
                    "max_abs_diff": 17,
                    "max_mean_abs_diff": 0.001,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 16,
                    "max_exceeded_channels": 27,
                    "mechanism": "Octaved domain-warp bilinear resample UV ties at warped-gradient crossing pixels (16 sparse flips).",
                },
                "filter__reindex": {
                    "max_abs_diff": 37,
                    "max_mean_abs_diff": 0.003,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 14,
                    "max_exceeded_channels": 36,
                    "mechanism": "Palette reindex nearest-entry lookup tie at color-distance boundaries (14 sparse flips).",
                },
                "filter__rotate": {
                    "max_abs_diff": 34,
                    "max_mean_abs_diff": 0.02,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 112,
                    "max_exceeded_channels": 290,
                    "mechanism": "Rotation resample bilinear UV ties concentrated at frame corners where the rotated domain leaves bounds (112 flips).",
                },
                "filter__scanlineError": {
                    "max_abs_diff": 205,
                    "max_mean_abs_diff": 0.02,
                    "ssim_min": 0.999,
                    "max_exceeded_pixels": 12,
                    "max_exceeded_channels": 36,
                    "mechanism": "Scanline displacement floor() boundary tie: combined_error lands within 1 ULP of a shift-quantization boundary in 12 scattered rows, displacing the sampled texel by one pixel (all 3 channels).",
                },
                "filter__spiral": {
                    "max_abs_diff": 15,
                    "max_mean_abs_diff": 0.007,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 231,
                    "max_exceeded_channels": 424,
                    "mechanism": "Spiral angle-warp bilinear resample UV ties at high-curvature arms (231 sparse flips).",
                },
                "filter__step": {
                    "max_abs_diff": 9,
                    "max_mean_abs_diff": 0.001,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 11,
                    "max_exceeded_channels": 11,
                    "mechanism": "Step/threshold quantization boundary tie at 11 scattered level-crossing pixels.",
                },
                "filter__tunnel": {
                    "max_abs_diff": 13,
                    "max_mean_abs_diff": 0.004,
                    "ssim_min": 0.9999,
                    "max_exceeded_pixels": 140,
                    "max_exceeded_channels": 240,
                    "mechanism": "Tunnel radial UV warp bilinear resample ties at depth-gradient boundaries (140 sparse flips).",
                },
                "filter__wormhole": {
                    "max_abs_diff": 197,
                    "max_mean_abs_diff": 0.41,
                    "ssim_min": 0.996,
                    "max_exceeded_pixels": 478,
                    "max_exceeded_channels": 1381,
                    "mechanism": "Strong radial wormhole UV warp displacement boundary ties: 478 sparse pixels sample an adjacent texel (all 3 channels).",
                },
            },
            policy["cases"],
        )

    def test_repository_filter_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            for name in FILTER_FIXTURES:
                # 61 strict fixtures stay byte-exact; the 15 exception cases carry
                # a single mad=2 pixel so every exception is exercised once (above
                # the tol-1 PASS bound, inside each measured policy). Cases with
                # allowed_exceeded_pixels pin the diff to their exact coordinate.
                pinned = {
                    "filter__lensWarp": (178, 225),
                    "filter__reindex": (233, 59),
                    "filter__spiral": (34, 66),
                }
                if name in pinned:
                    x, y = pinned[name]
                    changed = [(x, y, (129, 127, 127, 255))]
                elif name in FILTER_EXCEPTION_CASES:
                    changed = [(0, 0, (129, 127, 127, 255))]
                else:
                    changed = None
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                "--ssim-min",
                "0.99",
                "--manifest",
                str(FILTER_MANIFEST),
                "--exceptions",
                str(FILTER_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"ALLOWED_NEAR": 15, "PASS": 61}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class RepositoryRenderPolicyContractTests(unittest.TestCase):
    def _combined_render_manifest(self, root):
        # The gate concatenates both batch manifests into one grading pass.
        combined = root / "combined.tsv"
        combined.write_text(
            RENDER_MANIFEST.read_text() + RENDER_MESH_MANIFEST.read_text())
        return combined

    def test_repository_exposes_an_executable_render_gate(self):
        gate = ROOT / "parity" / "render-verify.sh"
        self.assertTrue(gate.is_file())
        source = gate.read_text()
        for required in (
            "render-manifest.tsv",
            "render-mesh-manifest.tsv",
            "render-exceptions.json",
            "meshes/sphere.obj",
            "batch-golden.mjs",
            "RenderDslBatchFromCommandLine",
            "--mesh",       # golden side loads the shared OBJ
            "-nmMesh",      # Unity side loads the same OBJ after Init
            "mesh0 loaded", # the gate fails closed if the OBJ never lands
            "--manifest",
            "--exceptions",
        ):
            self.assertIn(required, source)

    def test_repository_render_manifests_and_policy_are_exact(self):
        for manifest, expected in (
            (RENDER_MANIFEST, RENDER_FIXTURES),
            (RENDER_MESH_MANIFEST, RENDER_MESH_FIXTURES),
        ):
            lines = [
                line.split("\t")
                for line in manifest.read_text().splitlines()
                if line.strip() and not line.lstrip().startswith("#")
            ]
            self.assertEqual({parts[0] for parts in lines}, expected)
            self.assertTrue(all(len(parts) == 2 for parts in lines))
            self.assertTrue(all((ROOT / parts[1]).is_file() for parts in lines))

        self.assertTrue((ROOT / "parity" / "programs" / "meshes" / "sphere.obj").is_file())

        policy = json.loads(RENDER_EXCEPTIONS.read_text())
        self.assertEqual(1, policy["schema_version"])
        self.assertEqual(set(policy["cases"]), RENDER_EXCEPTION_CASES)
        self.assertEqual({}, policy["cases"])

    def test_repository_render_policy_is_exercised_by_the_real_grader(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            gold = root / "gold"
            cand = root / "cand"
            gold.mkdir()
            cand.mkdir()
            all_fixtures = RENDER_FIXTURES | RENDER_MESH_FIXTURES
            for name in all_fixtures:
                # All five render fixtures now pass at the byte tolerance.
                changed = None
                write_png(gold / f"{name}.golden.png", (127, 127, 127, 255), size=(256, 256))
                write_png(cand / f"{name}.png", (127, 127, 127, 255), size=(256, 256), changed=changed)

            completed, report = run_compare(
                gold,
                cand,
                root / "report.json",
                # The gate grades both batches through one combined manifest
                # (one exceptions file covers both); mirror that here.
                "--manifest",
                str(self._combined_render_manifest(root)),
                "--exceptions",
                str(RENDER_EXCEPTIONS),
            )

        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIsNotNone(report)
        assert report is not None
        self.assertEqual({"PASS": 5}, report["counts"])
        self.assertEqual([], report["unused_exceptions"])


class EffectDefinitionSpecificationTests(unittest.TestCase):
    VALID_TYPES = {
        "float", "int", "boolean", "vec2", "vec3", "vec4", "mat3",
        "color", "surface", "volume", "geometry", "member", "palette", "button",
        "string",
    }

    def test_registered_effect_definitions_satisfy_specification(self):
        definitions_dir = ROOT / "unity" / "com.noisemaker.hlsl" / "Effects"
        definitions = sorted(definitions_dir.glob("*/*.json"))
        self.assertEqual(len(definitions), 210)
        for definition_path in definitions:
            with self.subTest(file=definition_path.name):
                defn = json.loads(definition_path.read_text(encoding="utf-8"))
                eff_name = f"{defn.get('namespace', '?')}.{defn.get('func', '?')}"
                self.assertTrue(
                    isinstance(defn.get("name"), str) and defn["name"],
                    msg=f"Effect {eff_name} has invalid 'name'",
                )
                self.assertTrue(
                    isinstance(defn.get("namespace"), str) and defn["namespace"],
                    msg=f"Effect {eff_name} has invalid 'namespace'",
                )
                self.assertTrue(
                    isinstance(defn.get("func"), str) and defn["func"],
                    msg=f"Effect {eff_name} has invalid 'func'",
                )
                self.assertTrue(
                    isinstance(defn.get("passes"), list) and len(defn["passes"]) > 0,
                    msg=f"Effect {eff_name} has invalid 'passes'",
                )
                for p in defn["passes"]:
                    self.assertIsInstance(p, dict, msg=f"Effect {eff_name} pass is not a dict")
                    self.assertTrue(
                        isinstance(p.get("program"), str) and p["program"],
                        msg=f"Effect {eff_name} has invalid pass 'program'",
                    )
                globals_dict = defn.get("globals", {})
                if "globals" in defn:
                    self.assertIsInstance(globals_dict, dict, msg=f"Effect {eff_name} 'globals' not a dict")
                    for k, v in globals_dict.items():
                        self.assertIsInstance(v, dict, msg=f"Effect {eff_name} global '{k}' not a dict")
                        g_type = v.get("type")
                        self.assertTrue(
                            isinstance(g_type, str) and g_type,
                            msg=f"Effect {eff_name} global '{k}' missing valid 'type'",
                        )
                        self.assertIn(
                            g_type,
                            self.VALID_TYPES,
                            msg=f"Effect {eff_name} global '{k}' has unexpected type '{g_type}'",
                        )
                if "paramAliases" in defn:
                    self.assertIsInstance(defn["paramAliases"], dict,
                                          msg=f"Effect {eff_name} 'paramAliases' not a dict")
                    for old_name, new_name in defn["paramAliases"].items():
                        self.assertIsInstance(old_name, str, msg=f"Effect {eff_name} alias key not a string")
                        self.assertIsInstance(new_name, str, msg=f"Effect {eff_name} alias '{old_name}' target not a string")
                        self.assertIn(new_name, globals_dict,
                                      msg=f"Effect {eff_name} alias '{old_name}' targets undeclared global '{new_name}'")


class BatchGoldenBackendTests(unittest.TestCase):
    def test_backend_readback_reload_and_failure_exit(self):
        result = subprocess.run(
            ["node", "--test", str(ROOT / "parity/tests/batch-golden.test.mjs")],
            capture_output=True, text=True, timeout=30,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
