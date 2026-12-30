# Repository Guidance

- Cut releases with [`scripts/release.ps1`](scripts/release.ps1); do not hand-edit the release tag or version when that script is available.
- The release script is the semver source of truth. It compares the current public API baseline files against the latest `v*.*.*` tag to choose `major`, `minor`, or `patch`, using the last published tag as the version baseline. Only the release workflow creates tags after verifying both signed packages on NuGet.org.
- Keep `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` current before running the release script. If the public API changed, refresh the baselines and keep `PublicApiSnapshotTests` green first.
- Keep durable documentation free of branch, commit, deployment, point-in-time validation, test-count, package-count, exact-latest-version, and unfinished-work status. Put release history in the changelog and review outcomes in verification artifacts or pull requests.
