"""Reconcile signed public packages with protected main. Never upload packages."""
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import urllib.request
from xml.etree import ElementTree
import zipfile

REPO = "incursa/codex-dotnet"
PACKAGES = ("Incursa.OpenAI.Codex", "Incursa.OpenAI.Codex.Extensions")
SIGNER = "495d14c3c34dca19f4c505eeead21ca4e46e7171182413460c07ee364556e307"
FEED = "https://api.nuget.org/v3-flatcontainer/"
WORKFLOW = "publish-nuget-packages.yml"
STABLE = re.compile(r"(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)", re.ASCII)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def command(*args):
    return subprocess.check_output(args, text=True, timeout=120).strip()


def api(path):
    return json.loads(command("gh", "api", f"repos/{REPO}/{path}"))


def plan(commit):
    require(re.fullmatch("[a-f0-9]{40}", commit), "Invalid commit")
    return json.loads(command("pwsh", "-NoProfile", "-File", "scripts/release.ps1", "-Plan", "-Revision", commit))


def versions(package):
    with urllib.request.urlopen(FEED + package.lower() + "/index.json", timeout=30) as response:
        return {v for v in json.load(response)["versions"] if STABLE.fullmatch(v)}


def verify(package, version, folder):
    name = f"{package}.{version}.nupkg".lower()
    path = folder / name
    url = f"{FEED}{package.lower()}/{version}/{name}"
    with urllib.request.urlopen(url, timeout=60) as response:
        data = response.read(64 * 1024 * 1024 + 1)
    require(len(data) <= 64 * 1024 * 1024, "Oversized package")
    path.write_bytes(data)
    subprocess.run(["dotnet", "nuget", "verify", str(path), "--all",
                    "--certificate-fingerprint", SIGNER], check=True, timeout=180)
    with zipfile.ZipFile(path) as archive:
        spec, = [item for item in archive.infolist() if item.filename.endswith(".nuspec")]
        require(spec.file_size < 1024 * 1024, "Oversized package manifest")
        metadata = ElementTree.fromstring(archive.read(spec)).find("{*}metadata")
        require(metadata.findtext("{*}id") == package and metadata.findtext("{*}version") == version,
                "Unexpected package identity")
        repo = metadata.find("{*}repository")
        require(repo.get("url", "").removesuffix(".git") == f"https://github.com/{REPO}",
                "Unexpected source repository")
        return repo.get("commit")


def key(version):
    return tuple(map(int, version.split(".")))


def published(baseline, indexes):
    newer = sorted((v for v in set.union(*indexes) if key(v) > key(baseline)), key=key)
    if not newer:
        return None
    version = newer[0]
    require(all(version in index for index in indexes), f"Waiting for both packages at {version}")
    with tempfile.TemporaryDirectory() as folder:
        commits = {verify(package, version, Path(folder)) for package in PACKAGES}
    require(len(commits) == 1, "Package commits differ")
    commit = commits.pop()
    release = plan(commit)
    require(release == {"baseline": baseline, "version": version}, "Unexpected release or source history")
    return version, commit


def runs(workflow, commit, event):
    path = f"actions/workflows/{workflow}/runs?branch=main&head_sha={commit}&event={event}&per_page=100"
    result = api(path)
    require(result["total_count"] <= 100, "Ambiguous workflow history")
    return [run for run in result["workflow_runs"] if run["head_sha"] == commit
            and run["head_repository"]["id"] == 1190914687 and run["head_branch"] == "main"]


def requests(commit, version):
    return [run for run in runs(WORKFLOW, commit, "workflow_dispatch")
            if run["display_title"] == f"Publish {version}" and run["run_attempt"] == 1]


def missing_notes(baseline):
    tag = "v" + baseline
    subject = command("git", "for-each-ref", "--format=%(contents:subject)", "refs/tags/" + tag)
    if subject != "Verified NuGet release " + tag:
        return False
    return not any(release["tag_name"] == tag for release in api("releases?per_page=100"))


def reconcile():
    head = os.environ["GITHUB_SHA"]
    current = plan(head)
    baseline = current["baseline"]
    version = current["version"]
    if missing_notes(baseline):
        return "notes", baseline, command("git", "rev-parse", "v" + baseline + "^{commit}")
    if not version and command("git", "rev-parse", "v" + baseline + "^{commit}") == head:
        return
    ready = published(baseline, [versions(package) for package in PACKAGES])
    if ready:
        version, commit = ready
        require(any(run["conclusion"] == "success" for run in requests(commit, version)),
                "Missing successful promotion request for published commit")
        print(f"Verified both signed packages at {version} from {commit}")
        return "tag", version, commit
    if not version:
        return
    if requests(head, version):
        print(f"Already requested {version} for {head}")
        return
    if not any(run["conclusion"] == "success" for run in runs("ci.yml", head, "push")):
        print("Waiting for successful main CI")
        return
    return "request", version, head


if __name__ == "__main__":
    require(os.environ["GITHUB_REPOSITORY"] == REPO and os.environ["GITHUB_REF"] == "refs/heads/main"
            and os.environ["GITHUB_REF_PROTECTED"] == "true", "Expected protected main")
    result = reconcile()
    if result:
        action, version, commit = result
        require(STABLE.fullmatch(version) and re.fullmatch("[a-f0-9]{40}", commit), "Invalid release")
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"action={action}\nversion={version}\ncommit={commit}", file=output)
