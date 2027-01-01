"""Exercise candidate preparation using local Release builds. No upload or signing."""
import hashlib
from io import BytesIO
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
POLICY = ROOT / ".github/signing"
SIGNING = runpy.run_path(str(POLICY / "prepare-nuget.py"))
BATCH = runpy.run_path(str(POLICY / "producer_batch_guard.py"))
PROFILE = json.loads((POLICY / "producer-profile.json").read_bytes(), object_pairs_hook=BATCH["guard"].unique)
BINDING = "8628c054b3ebc920473ab246e91177921ca9e07dd4c8ee1e8608a6957ed4a5b3"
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


def check_batch(folder, version, commit, public):
    """Verify the same artifact lookup and ZIP bytes as the producer, entirely in memory."""
    tests = TestCase()
    repo = SIGNING["REPOSITORY"]
    owner = 1190914687
    workflow = ".github/workflows/publish-nuget-packages.yml"
    tests.assertEqual(BATCH["digest"](PROFILE), BINDING)
    tests.assertEqual(PROFILE["job"], "construct-nuget")
    tests.assertEqual([p["id"] for p in PROFILE["packages"]], list(PACKAGES))
    event = dict(repository=dict(full_name=repo, id=owner, private=False, fork=False, default_branch="main"),
                 inputs=dict(version=version, sign_only=str(not public).lower(),
                             request_signed_promotion=str(public).lower()))
    env = dict(SIGNED_ONLY="true", GITHUB_REPOSITORY=repo, GITHUB_REPOSITORY_ID=str(owner),
               GITHUB_EVENT_NAME="workflow_dispatch", GITHUB_RUN_ATTEMPT="1", GITHUB_RUN_ID="101",
               GITHUB_REF="refs/heads/main", GITHUB_REF_PROTECTED="true", GITHUB_SHA=commit,
               GITHUB_WORKFLOW_REF=f"{repo}/{workflow}@refs/heads/main", GITHUB_WORKFLOW_SHA=commit,
               SOURCE_ARTIFACT="202")
    run = dict(id=101, head_sha=commit, head_branch="main", repository_id=owner, head_repository_id=owner)
    endpoint = f"repos/{repo}/actions/artifacts/202"
    files = {p.name: p.read_bytes() for p in folder.iterdir()}

    def verify(*, contents=files, profile=PROFILE, source=run, repository=event["repository"], **changes):
        buffer = BytesIO()
        with ZipFile(buffer, "w") as archive:
            for name, data in contents.items():
                archive.writestr(name, data)
        blob = buffer.getvalue()
        digest = hashlib.sha256(blob).hexdigest()
        record = dict(id=202, name="candidate-nuget-101-1", expired=False, workflow_run=source,
                      size_in_bytes=len(blob), digest="sha256:" + digest)
        responses = {endpoint: json.dumps(record), endpoint + "/zip": blob}
        with patch.object(BATCH["guard"], "api", side_effect=responses.__getitem__):
            return BATCH["candidate"](profile, dict(event, repository=repository), dict(env, SOURCE_DIGEST=digest) | changes)

    destination = "public" if public else "sign-only"
    mode = "request-signed-promotion" if public else "sign-only"
    tests.assertEqual(verify(), dict(profile=BINDING, version=version, mode=mode, destination=destination))
    for change in (dict(fork=True), dict(fork="false"), dict(private=True), dict(private=None),
                   dict(default_branch="dev"), dict(id=1), dict(full_name="other/project")):
        with tests.assertRaises(ValueError):
            verify(repository=dict(event["repository"], **change))
    for changes in (dict(SIGNED_ONLY="false"), dict(GITHUB_RUN_ATTEMPT="2"), dict(GITHUB_REF_PROTECTED="false"),
                    dict(GITHUB_EVENT_NAME="pull_request"), dict(GITHUB_REF="refs/tags/v1.0.0"),
                    dict(GITHUB_WORKFLOW_SHA="0" * 40), dict(SOURCE_DIGEST="0" * 64),
                    dict(profile=dict(PROFILE, packages=PROFILE["packages"][:1])),
                    dict(source=dict(run, head_repository_id=1))):
        with tests.assertRaises(ValueError):
            verify(**changes)

    # Recompute the outer ZIP hash so these mutations exercise the inner checks.
    manifest = json.loads(files["release-manifest.json"])
    for change in (dict(artifactMetadata={} if public else {"publicationDestination": "public"}),
                   dict(artifacts=manifest["artifacts"][:1]), dict(sourceCommitSha="0" * 40)):
        altered = json.dumps(dict(manifest, **change)).encode()
        with tests.assertRaises(ValueError):
            verify(contents=files | {"release-manifest.json": altered})
    for item in manifest["artifacts"]:
        with tests.assertRaisesRegex(ValueError, "Wrong package digest"):
            verify(contents=files | {item["file"]: b"altered"})
    print(f"Verified {mode} batch and rejection cases offline")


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

        public = Path(work) / "promotion"
        staging = shutil.copytree(inputs, Path(work) / "promotion-inputs")
        with patch.dict(os.environ, SIGN_ONLY="false", PROMOTION="true"):
            SIGNING["prepare"](staging, public, "nuget-packages", PACKAGES, 128 * 1024 ** 2)
        check_batch(public, version, commit, public=True)

        target = Path(work) / "candidate"
        SIGNING["prepare"](inputs, target, "nuget-packages", PACKAGES, 128 * 1024 ** 2)
        check_batch(target, version, commit, public=False)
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
