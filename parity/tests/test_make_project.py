import importlib.machinery
import importlib.util
import json
import os
import sys
import tempfile
import unittest
from unittest import mock
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "parity" / "make-project.py"


class MakeProjectTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue(SCRIPT.is_file(), "the parity project generator is missing")
        loader = importlib.machinery.SourceFileLoader("unity_make_project", str(SCRIPT))
        spec = importlib.util.spec_from_loader(loader.name, loader)
        self.module = importlib.util.module_from_spec(spec)
        sys.modules[loader.name] = self.module
        loader.exec_module(self.module)

    def generate(self, name):
        work = self.tmp / name
        target = work / "project"
        target.parent.mkdir(parents=True)
        self.module.make_project(target)
        return target

    def setUp_temp(self):
        self.ctx = tempfile.TemporaryDirectory()
        self.tmp = Path(self.ctx.name)
        self.addCleanup(self.ctx.cleanup)

    def test_project_matches_the_parity_entrypoint_validators(self):
        self.setUp_temp()
        loader = importlib.machinery.SourceFileLoader(
            "unity_parity_summary_for_make_project", str(ROOT / "scripts" / "parity-summary"))
        spec = importlib.util.spec_from_loader(loader.name, loader)
        summary = importlib.util.module_from_spec(spec)
        sys.modules[loader.name] = summary
        loader.exec_module(summary)
        target = self.generate("validated")
        summary.validate_project(target)
        summary.validate_package(ROOT, target)
        self.assertEqual(self.module.package_files(target / "Packages/com.noisemaker.hlsl"),
                         self.module.package_files(ROOT / "unity/com.noisemaker.hlsl"))

    def test_project_is_deterministic_and_records_no_editor_version(self):
        self.setUp_temp()
        first = self.generate("first")
        second = self.generate("second")
        self.assertEqual(self.module.package_files(first), self.module.package_files(second))
        settings = (first / "ProjectSettings/ProjectSettings.asset").read_text()
        self.assertIn("m_ActiveColorSpace: 1", settings)
        self.assertEqual(json.loads((first / "Packages/manifest.json").read_text()), {})
        self.assertFalse((first / "ProjectVersion.txt").exists(),
                         "the generated project must not pin an editor version")
        self.assertTrue((first / "Assets").is_dir() and not any((first / "Assets").iterdir()))

    def test_refuses_a_nonempty_target_and_a_missing_package(self):
        self.setUp_temp()
        occupied = self.tmp / "occupied"
        occupied.mkdir()
        (occupied / "keep").write_text("")
        with self.assertRaises(ValueError):
            self.module.make_project(occupied)
        missing = self.tmp / "missing"
        missing.mkdir()
        real = self.module.PACKAGE
        try:
            self.module.PACKAGE = missing / "nope"
            with self.assertRaises(ValueError):
                self.module.make_project(self.tmp / "elsewhere")
        finally:
            self.module.PACKAGE = real
        self.assertFalse((self.tmp / "elsewhere").exists(),
                         "a failed generation must leave no partial project")

    def test_reuse_keeps_the_warm_library_and_refreshes_managed_files(self):
        self.setUp_temp()
        first = self.module.make_project(self.tmp / "proj")
        library = first / "Library"
        library.mkdir()
        (library / "banked.asset").write_text("warm")
        second = self.module.make_project(first)
        self.assertEqual(second, first)
        self.assertTrue((library / "banked.asset").is_file(),
                        "reuse must keep the warm Library")
        self.assertEqual(json.loads((second / "Packages/manifest.json").read_text()), {})
        occupied = self.tmp / "occupied"
        occupied.mkdir()
        (occupied / "keep").write_text("")
        with self.assertRaises(ValueError):
            self.module.make_project(occupied)

    def test_reuse_accepts_the_unity_import_leftovers(self):
        self.setUp_temp()
        first = self.module.make_project(self.tmp / "proj")
        (first / "Library").mkdir()
        (first / "Library/banked.asset").write_text("warm")
        (first / "Noisemaker.Hlsl.Runtime.csproj").write_text("ide")
        (first / "proj.slnx").write_text("ide")
        (first / ".vscode").mkdir()
        (first / ".vscode/settings.json").write_text("{}")
        (first / "Assets/Resources").mkdir()
        (first / "Assets/Resources.meta").write_text("meta")
        second = self.module.make_project(first)
        self.assertEqual(second, first)
        self.assertTrue((first / "Library/banked.asset").is_file(),
                        "reuse must keep the warm Library")
        self.assertTrue((first / "Noisemaker.Hlsl.Runtime.csproj").is_file())
        self.assertTrue((first / ".vscode/settings.json").is_file())
        self.assertFalse(list((first / "Assets").iterdir()),
                         "reuse must clear the import leftovers in Assets")
        (first / "Assets/keep").write_text("data")
        with self.assertRaises(ValueError):
            self.module.make_project(first)

    def test_records_the_importing_editor_version_when_unity_is_set(self):
        self.setUp_temp()
        stub = self.tmp / "unity-stub"
        stub.write_text("#!/bin/sh\necho '6000.3.16f1 (a56f230f6470)'\n")
        stub.chmod(0o755)
        with mock.patch.dict(os.environ, {"UNITY": str(stub)}):
            first = self.generate("versioned")
            second = self.generate("versioned-2")
        text = (first / "ProjectSettings/ProjectVersion.txt").read_text()
        self.assertIn("m_EditorVersion: 6000.3.16f1", text)
        self.assertIn("m_EditorVersionWithRevision: 6000.3.16f1 (a56f230f6470)", text)
        self.assertEqual((first / "ProjectSettings/ProjectVersion.txt").read_bytes(),
                         (second / "ProjectSettings/ProjectVersion.txt").read_bytes())

    def test_records_no_editor_version_and_no_registry_manifest_without_unity(self):
        self.setUp_temp()
        environment = dict(os.environ)
        environment.pop("UNITY", None)
        with mock.patch.dict(os.environ, environment, clear=True):
            target = self.generate("unversioned")
        self.assertFalse((target / "ProjectSettings/ProjectVersion.txt").exists())
        self.assertEqual(json.loads((target / "Packages/manifest.json").read_text()), {})

    def test_licensing_client_setup_is_guarded_and_sanitized(self):
        self.setUp_temp()
        spawned = []
        real_popen = self.module._SPAWN

        def record(*argv, **kwargs):
            spawned.append((argv, kwargs))
            return mock.Mock()

        self.module._SPAWN = record
        self.addCleanup(setattr, self.module, "_SPAWN", real_popen)
        with mock.patch.object(sys, "platform", "darwin"):
            self.module.ensure_licensing_client()  # no UNITY: nothing to spawn
            self.assertEqual(spawned, [])
            hub = self.tmp / "hub"
            macos = hub / "Contents/MacOS"
            macos.mkdir(parents=True)
            (macos / "Unity").write_text("#!/bin/sh\n")
            helpers = hub / "Contents/Helpers/UnityLicensingClient.app/Contents/MacOS"
            helpers.mkdir(parents=True)
            (helpers / "Unity.Licensing.Client").write_text("#!/bin/sh\n")
            self.module.ensure_licensing_client()  # missing client file: nothing to spawn
            self.assertEqual(spawned, [])
            self.addCleanup(os.environ.pop, "UNITY", None)
            os.environ["UNITY"] = str(macos / "Unity")
            self.module.ensure_licensing_client()
            self.assertEqual(len(spawned), 1)
            argv, kwargs = spawned[0]
            self.assertTrue(str(argv[0][0]).endswith("Unity.Licensing.Client"))
            self.assertTrue(kwargs.get("start_new_session"))
            env = kwargs["env"]
            self.assertEqual(env["HOME"], os.environ.get("HOME") or str(Path.home()))
            self.assertEqual(env["PATH"], "/usr/bin:/bin:/usr/sbin:/sbin")
            self.assertTrue(env["TMPDIR"])
            self.module.licensing_client_running = \
                lambda: True  # an existing client must not be restarted
            self.module.ensure_licensing_client()
            self.assertEqual(len(spawned), 1)


if __name__ == "__main__":
    unittest.main()
