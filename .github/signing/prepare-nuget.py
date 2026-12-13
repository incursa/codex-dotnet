"""Prepare a flat, content-addressed signing request from a qualified build."""
import hashlib
import json
import os
import re
import stat
import subprocess
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from tempfile import TemporaryDirectory

ENV = os.environ
REPOSITORY = "incursa/codex-dotnet"
CORE = "Incursa.OpenAI.Codex"
PACKAGES = (CORE, CORE + ".Extensions")
RIO_ICON = "285afd328504cf349935ac7f2f42956dde3c087e1736058356df9b1d19d71b11"
MANIFEST = "release-manifest.json"
VERSION = r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}"
FILE = r"[A-Za-z0-9][A-Za-z0-9._+-]{0,180}"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def download(folder, limit):
    """Use only the named artifact from the first attempt of this run."""
    run = ENV["GITHUB_RUN_ID"]
    repo = ENV["GITHUB_REPOSITORY"]
    name = ENV["BUILD_ARTIFACT"]
    require(ENV["GITHUB_RUN_ATTEMPT"] == "1" and name.strip(), "Fresh build required")
    base = f"repos/{repo}/actions"
    data = json.loads(subprocess.check_output([
        "gh", "api", f"{base}/runs/{run}/artifacts?per_page=100"
    ]))
    require(data["total_count"] <= 100, "Unexpected artifact count")
    [item] = [a for a in data["artifacts"] if a["name"] == name]
    source = item["workflow_run"]
    require(not item["expired"] and str(source["id"]) == run
            and source["head_sha"] == ENV["GITHUB_SHA"] and source["head_branch"] == "main"
            and str(source["repository_id"]) == ENV["GITHUB_REPOSITORY_ID"]
            and source["head_repository_id"] == source["repository_id"]
            and 0 < item["size_in_bytes"] <= limit, "Wrong source or size")
    archive = folder / "build.zip"
    with archive.open("xb") as stream:
        subprocess.run(["gh", "api", f"{base}/artifacts/{item['id']}/zip"], stdout=stream, check=True)
    require(archive.stat().st_size == item["size_in_bytes"]
            and "sha256:" + digest(archive) == item["digest"], "Build archive digest mismatch")
    return archive


def unpack(archive, folder, limit):
    seen = set()
    with zipfile.ZipFile(archive) as bundle:
        members = bundle.infolist()
        require(len(members) <= 256 and sum(m.file_size for m in members) <= limit,
                "Build archive exceeds limits")
        for member in members:
            name = member.orig_filename
            # The shared build includes test reports. Never extract or sign them.
            if re.fullmatch(r"TestResults/unit/[A-Za-z0-9_.-]+[.]trx", name):
                continue
            require(re.fullmatch(FILE, name) and name.casefold() not in seen
                    and not stat.S_ISLNK(member.external_attr >> 16), "Unsafe build member")
            seen.add(name.casefold())
            with (folder / name).open("xb") as target, bundle.open(member) as source:
                while block := source.read(1024 * 1024):
                    target.write(block)


def package_index(rows):
    return {
        row["file"]: (row["sha256"], row["metadata"]["packageId"], row["metadata"]["packageVersion"])
        for row in rows
    }


def prepare(source, target, kind, identities, limit):
    expected = set(identities)
    require(expected == set(PACKAGES) and len(identities) == len(PACKAGES), "Invalid signing policy")
    require(ENV["GITHUB_REPOSITORY"] == REPOSITORY and re.fullmatch("[0-9a-f]{40}", ENV["GITHUB_SHA"]),
            "Unexpected package source")
    require(ENV.get("SIGNED_ONLY") == "true" and (ENV.get("SIGN_ONLY"), ENV.get("PROMOTION"))
            in {("true", "false"), ("false", "true")}, "Choose one signed release mode")
    items = []
    versions = set()
    for path, identity, version, metadata in payloads(source, expected):
        require(identity in expected and re.fullmatch(FILE, path.name), "Unexpected payload")
        expected.remove(identity)
        require(len(version) <= 80 and re.fullmatch(VERSION, version, re.ASCII), "Invalid version")
        versions.add(version)
        items.append({"file": path.name, "metadata": metadata, "sha256": digest(path)})
    require(not expected and len(versions) == 1, "Missing payloads or mixed versions")
    requested = ENV["REQUESTED_VERSION"]
    require(requested in versions, "Package differs from the requested version")
    if (source / MANIFEST).exists():
        qualified = json.loads((source / MANIFEST).read_text(encoding="utf-8-sig"))
        require(qualified["artifactKind"] == kind
                and not any(k.casefold() == "signing" for k in qualified.get("artifactMetadata", {}))
                and qualified["sourceCommitSha"] == ENV["GITHUB_SHA"]
                and qualified["sourceRepository"].lower() == ENV["GITHUB_REPOSITORY"].lower()
                and qualified["releaseVersion"] in versions
                and len(qualified["artifacts"]) == len(items)
                and package_index(qualified["artifacts"])
                == package_index(items),
                "Qualified manifest disagrees with the package bytes or source")
    manifest = {
        "schemaVersion": 1, "artifactKind": kind, "releaseVersion": versions.pop(),
        "sourceRepository": ENV["GITHUB_REPOSITORY"], "sourceCommitSha": ENV["GITHUB_SHA"],
        "createdAt": datetime.now(timezone.utc).isoformat(), "artifacts": items,
        "artifactMetadata": {}, "evidence": [],
    }
    if ENV["PROMOTION"] == "true":
        manifest["artifactMetadata"]["publicationDestination"] = "public"
    target.mkdir()
    for item in items:
        (source / item["file"]).rename(target / item["file"])
    (target / MANIFEST).write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    require(sum(p.stat().st_size for p in target.iterdir()) <= limit, "Candidate exceeds size limit")


def main():
    kind = ENV["PROFILE"]
    require(kind == "nuget-packages", "Unexpected signing profile")
    limit = 128 * 1024 ** 2
    with TemporaryDirectory(dir=ENV["RUNNER_TEMP"]) as tmp:
        root = Path(tmp)
        archive = download(root, limit)
        source = root / "payload"
        source.mkdir()
        unpack(archive, source, limit)
        prepare(source, Path(ENV["RUNNER_TEMP"]) / "candidate", kind, json.loads(ENV["IDENTITIES"]), limit)


def check_library(package, node, identity, version):
    assembly = f"lib/net10.0/{identity}"
    names = package.namelist()
    core, = [name for name in names if re.fullmatch(
        r"package/services/metadata/core-properties/[a-f0-9]{32}\.psmdcp", name)]
    expected = {"_rels/.rels", "[Content_Types].xml", core, identity + ".nuspec",
                "README.md", "icon.png", assembly + ".dll", assembly + ".xml"}
    require(len(names) == len(expected) and set(names) == expected, "Unexpected package inventory")
    require(hashlib.sha256(package.read("icon.png")).hexdigest() == RIO_ICON, "Unexpected package artwork")
    for field, value in (("authors", "Samuel McAravey"), ("icon", "icon.png"),
                         ("readme", "README.md"), ("license", "Apache-2.0")):
        element, = node.findall("{*}" + field)
        require(element.text == value, "Unexpected package metadata")
    repository, = node.findall("{*}repository")
    require(repository.get("type") == "git" and repository.get("url") == f"https://github.com/{REPOSITORY}"
            and repository.get("commit") == ENV["GITHUB_SHA"], "Unexpected package provenance")
    dependencies, = node.findall("{*}dependencies")
    group, = dependencies.findall("{*}group")
    require(len(dependencies) == 1, "Unexpected dependency group")
    require(group.get("targetFramework") == "net10.0", "Unexpected package framework")
    local = [(dep.get("id"), dep.get("version")) for dep in group
             if dep.get("id", "").casefold().startswith("incursa.")]
    require(local == ([] if identity == CORE else [(CORE, version)]), "Unexpected first-party dependency")


def payloads(source, expected):
    import xml.etree.ElementTree as xml

    for path in sorted(source.iterdir()):
        if path.name == MANIFEST:
            continue
        require(path.suffix == ".nupkg", "Unexpected signing input")
        with zipfile.ZipFile(path) as package:
            entries = package.infolist()
            require(len(entries) <= 512 and sum(e.file_size for e in entries) <= 128 * 1024 ** 2
                    and all(e.orig_filename == e.filename and 0 < e.file_size <= 32 * 1024 ** 2
                            for e in entries), "Unexpected library layout")
            require(not any(e.filename.lower() == ".signature.p7s" for e in entries),
                    "Package already signed")
            [entry] = [e for e in entries if e.filename.lower().endswith(".nuspec")]
            require(entry.file_size < 1024 * 1024 and "/" not in entry.filename, "Invalid nuspec")
            data = package.read(entry)
            require(b"\0" not in data and b"<!DOCTYPE" not in data.upper(), "Invalid XML")
            [node] = xml.fromstring(data).findall("{*}metadata")
            require(len(node.findall("{*}id")) == len(node.findall("{*}version")) == 1,
                    "Ambiguous package identity")
            package_id = node.findtext("{*}id")
            version = node.findtext("{*}version")
            require(path.name == f"{package_id}.{version}.nupkg", "Package identity mismatch")
            require(package_id in expected, "Unexpected package identity")
            check_library(package, node, package_id, version)
            yield path, package_id, version, {"packageId": package_id, "packageVersion": version}


if __name__ == "__main__":
    main()
