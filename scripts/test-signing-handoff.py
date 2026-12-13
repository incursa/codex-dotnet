"""Exercise candidate preparation using local Release builds. No upload or signing."""
import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from unittest import TestCase
from unittest.mock import patch
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
SIGNING = runpy.run_path(str(ROOT / ".github/signing/prepare-nuget.py"))
PACKAGES = SIGNING["PACKAGES"]
require = SIGNING["require"]


def check_rejections(source, files, work):
    """Exercise fail-closed checks against copies of the real packages."""
    tests = TestCase()
    inputs = work / "rejected"
    inputs.mkdir()

    def reject(message, **changes):
        with patch.dict(os.environ, changes), tests.assertRaisesRegex(ValueError, message):
            SIGNING["prepare"](inputs, work / "invalid", "nuget-packages", PACKAGES, 128 * 1024 ** 2)

    reject("Choose one signed release mode", SIGNED_ONLY="false")
    reject("Choose one signed release mode", PROMOTION="true")
    reject("Choose one signed release mode", SIGN_ONLY="false")

    # Replace the extensions package in isolation so the original bytes stay untouched.
    core, extensions = files
    shutil.copyfile(source / core, inputs / core)
    reject("Missing payloads")
    reject("Unexpected package provenance", GITHUB_SHA="0" * 40)
    with ZipFile(source / extensions) as original:
        for member, message in (("icon.png", "Unexpected package artwork"),
                                ("unreviewed.dll", "Unexpected package inventory"),
                                (".signature.p7s", "Package already signed")):
            with ZipFile(inputs / extensions, "w") as altered:
                for name in original.namelist():
                    if name != member:
                        altered.writestr(name, original.read(name))
                altered.writestr(member, b"unexpected")
            reject(message)


def qualify(version):
    source = ROOT / "artifacts/packages"
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    files = {f"{identity}.{version}.nupkg": identity for identity in PACKAGES}
    require({p.name for p in source.glob("*.nupkg")} == set(files), "Unexpected Release package set")
    env = dict(GITHUB_SHA=commit, GITHUB_REPOSITORY=SIGNING["REPOSITORY"], REQUESTED_VERSION=version,
               SIGNED_ONLY="true", SIGN_ONLY="true", PROMOTION="false")
    with TemporaryDirectory() as work, patch.dict(os.environ, env):
        check_rejections(source, files, Path(work))
        inputs = Path(work) / "inputs"
        inputs.mkdir()
        for filename, identity in files.items():
            path = source / filename
            project = ROOT / "src" / identity
            with ZipFile(path) as package:
                for ext in (".dll", ".xml"):
                    member = f"lib/net10.0/{identity}{ext}"
                    output = project / "bin/Release/net10.0" / (identity + ext)
                    require(package.read(member) == output.read_bytes(), f"Wrong build output for {member}")
                require(package.read("README.md") == (project / "README.md").read_bytes(),
                        "Incorrect package readme")
                require(package.read("icon.png") == (ROOT / "NuGet/icon.png").read_bytes(),
                        "Incorrect package artwork")
            shutil.copyfile(path, inputs / filename)

        target = Path(work) / "candidate"
        SIGNING["prepare"](inputs, target, "nuget-packages", PACKAGES, 128 * 1024 ** 2)
        manifest = json.loads((target / "release-manifest.json").read_bytes())
        require(manifest["artifactMetadata"] == {} and manifest["releaseVersion"] == version
                and manifest["sourceCommitSha"] == commit and manifest["sourceRepository"] == env["GITHUB_REPOSITORY"]
                and len(manifest["artifacts"]) == len(files), "Unexpected sign-only manifest")
        for item in manifest["artifacts"]:
            filename = item["file"]
            identity = files.pop(filename)
            digest = hashlib.sha256((source / filename).read_bytes()).hexdigest()
            require(item["metadata"] == {"packageId": identity, "packageVersion": version}
                    and item["sha256"] == digest, "Unexpected candidate identity or digest")
            print(f"{filename} {digest} lib/net10.0/{identity}.dll")


if __name__ == "__main__":
    default = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
    qualify(sys.argv[1] if len(sys.argv) == 2 else default)
