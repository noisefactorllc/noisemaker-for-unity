#!/usr/bin/env python3
"""Create a deterministic Unity project for the parity harness.

The parity entrypoints (scripts/parity-summary, parity/*-verify.sh) need a
Unity project that embeds the com.noisemaker.hlsl package and uses Linear
color space. The repository ships no project, so every licensed-editor
platform (macOS, Windows, Linux) previously needed a hand-built one. This
script writes that project from the current source tree, so each platform's
qualification run starts from the same deterministic bytes.

The project is minimal by design: an empty Assets folder, an empty
package manifest, a PlayerSettings asset with
Linear color space, and the package copied into Packages/. It records no
editor version, so any Unity 6000.0+ editor can import it. After an editor
imports the project, scripts/parity-summary's validate_project and
validate_package accept it.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PACKAGE = ROOT / "unity/com.noisemaker.hlsl"

PROJECT_SETTINGS = """%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!129 &1
PlayerSettings:
  m_ActiveColorSpace: 1
"""

# An empty manifest keeps the Package Manager from touching its cache under
# sandboxes that deny writes to ~/Library/Caches. Built-in modules referenced
# by the package resolve locally and are auto-referenced, with no registry
# fetch and no template fallback. The lock pins that same resolution: without
# it a fresh project's first import applies Unity's default template manifest
# and fetches registry packages, which a sandbox without that route rejects.
MANIFEST = {}
PACKAGES_LOCK = """{
    "dependencies": {
        "com.noisemaker.hlsl": {
            "version": "file:com.noisemaker.hlsl",
            "depth": 0,
            "source": "embedded",
            "dependencies": {}
        }
    }
}
"""


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def package_files(package):
    files = {}
    for path in sorted(package.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"package contains a symbolic link: {path}")
        if path.is_file():
            files[path.relative_to(package).as_posix()] = sha256(path)
    return files


def editor_version_text():
    """ProjectVersion.txt body for the $UNITY editor, or None when unknown.

    Without this file, a project's first import makes the package manager
    apply Unity's default template manifest and fetch registry packages
    through the run's network route; that fetch alone outlasts a bounded
    engine command. provision_project_version in scripts/parity-summary
    guards its own import path; every other importer of a generated project
    needs the same protection at generation time.
    """
    unity = os.environ.get("UNITY")
    if not unity:
        return None
    try:
        reported = subprocess.run([unity, "-version"], capture_output=True,
                                  text=True, check=True, timeout=60).stdout
    except (OSError, subprocess.SubprocessError):
        return None
    words = reported.split()
    if not words:
        return None
    version = words[0]
    revision = reported if "(" in reported else version
    return f"m_EditorVersion: {version}\nm_EditorVersionWithRevision: {revision}\n"


def record_editor_version(target):
    """Write ProjectVersion.txt when absent and the importing editor is known."""
    path = Path(target) / "ProjectSettings/ProjectVersion.txt"
    if path.is_file():
        return
    text = editor_version_text()
    if text is not None:
        path.write_text(text)


def make_project(target):
    target = Path(target)
    if not PACKAGE.is_dir() or PACKAGE.is_symlink():
        raise ValueError(f"regular package directory is missing: {PACKAGE}")
    source = package_files(PACKAGE)
    if not source:
        raise ValueError("package is empty")
    if target.exists() and any(target.iterdir()):
        # Reuse a generated project in place. A regenerate-and-wipe setup
        # throws away the imported Library, forces a minutes-long cold import
        # inside one engine command, and the runner kills such a command.
        # Refreshing the managed files keeps the warm import state.
        # Reuse must also accept the state a completed Unity import leaves
        # behind: editor-IDE artifacts next to the managed files (.csproj,
        # .sln/.slnx, .vscode, .idea, .DS_Store) and an empty Assets/Resources
        # folder with its .meta. Refusing that state makes every later setup
        # run wipe the project, and each attempt then pays the minutes-long
        # cold import that the runner's per-command deadline kills.
        allowed = {"Assets", "Packages", "ProjectSettings", "Library",
                   "Temp", "Logs", "obj", "UserSettings"}
        ide_artifact = re.compile(r"^(?:\.(?:DS_Store|idea|vscode)|.+\.(?:csproj|sln|slnx))$")
        if any(name not in allowed and not ide_artifact.match(name)
               for name in (entry.name for entry in target.iterdir())):
            raise ValueError(f"unexpected content in project directory: {target}")
        assets = target / "Assets"
        if not assets.is_dir():
            raise ValueError(f"Assets must stay empty for reuse: {target}")
        for entry in assets.iterdir():
            if (entry.is_dir() and any(entry.iterdir())) or (
                    entry.is_file() and not entry.name.endswith(".meta")):
                raise ValueError(f"Assets must stay empty for reuse: {target}")
        for entry in assets.iterdir():
            if entry.is_dir():
                shutil.rmtree(entry)
            else:
                entry.unlink()
        embedded = target / "Packages/com.noisemaker.hlsl"
        shutil.rmtree(embedded, ignore_errors=True)
        embedded.mkdir(parents=True)
        for name in source:
            destination = embedded / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(PACKAGE / name, destination)
        (target / "Packages/manifest.json").write_text(
            json.dumps(MANIFEST, indent=4) + "\n")
        lock = target / "Packages/packages-lock.json"
        if not lock.is_file():
            lock.write_text(PACKAGES_LOCK)
        (target / "ProjectSettings/ProjectSettings.asset").write_text(PROJECT_SETTINGS)
        record_editor_version(target)
        written = package_files(embedded)
        if written != source:
            raise ValueError("embedded package differs from the source package")
        return target
    try:
        embedded = target / "Packages/com.noisemaker.hlsl"
        embedded.mkdir(parents=True)
        for name in source:
            destination = embedded / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(PACKAGE / name, destination)
        (target / "Assets").mkdir()
        settings = target / "ProjectSettings"
        settings.mkdir()
        (settings / "ProjectSettings.asset").write_text(PROJECT_SETTINGS)
        (target / "Packages/manifest.json").write_text(
            json.dumps(MANIFEST, indent=4) + "\n")
        record_editor_version(target)
        written = package_files(embedded)
        if written != source:
            raise ValueError("embedded package differs from the source package")
        return target
    except BaseException:
        shutil.rmtree(target, ignore_errors=True)
        raise


def licensing_client_path():
    """Path of the licensing client that ships next to the $UNITY editor."""
    unity = os.environ.get("UNITY")
    if not unity or sys.platform != "darwin":
        return None
    client = (Path(unity).resolve().parent.parent /
              "Helpers/UnityLicensingClient.app/Contents/MacOS/Unity.Licensing.Client")
    return client if client.is_file() else None


def licensing_client_running():
    """True when a licensing client is already running."""
    return subprocess.run(["pgrep", "-f", "Unity.Licensing.Client"],
                          capture_output=True).returncode == 0


_SPAWN = subprocess.Popen


def ensure_licensing_client():
    """Start a licensing client the editor can reach, before any editor command.

    A sandboxed editor environment can stop the client the editor spawns from
    starting: the client then fails to create its runtime, and the editor
    stalls in 60-second licensing retries inside a bounded engine command
    until the runner deadline kills it. A client started with a plain
    environment serves every editor command through its local channel, so
    start one when none is running and leave the editor's own behavior intact.
    """
    client = licensing_client_path()
    if client is None or licensing_client_running():
        return
    home = os.environ.get("HOME") or str(Path.home())
    env = {"HOME": home, "PATH": "/usr/bin:/bin:/usr/sbin:/sbin",
           "TMPDIR": tempfile.mkdtemp(prefix="unity-licensing-")}
    _SPAWN([str(client), "--run"], env=env, start_new_session=True,
           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "target",
        help="directory for the generated project (must be empty, or a previously generated project to reuse)")
    args = parser.parse_args()
    try:
        target = make_project(Path(args.target))
    except (OSError, ValueError) as exc:
        print(f"make-project: {exc}", file=sys.stderr)
        return 1
    print(f"parity project created at {target}")
    ensure_licensing_client()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
