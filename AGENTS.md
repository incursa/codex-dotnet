# Repository Guidance

- Use [`scripts/release.ps1 -Plan`](scripts/release.ps1) to preview manual qualification. Do not hand-edit the release tag or version.
- Main CI uses `scripts/release.ps1 -ComparisonVersion` to build both comparison packages at the highest merged stable release tag. The shared release workflow compares compiled packages with NuGet.org to choose the automatic version. The local preview compares shipped API text against the same tag. Resolve discrepancies before manual qualification. Only the release workflow creates tags after verifying both signed packages on NuGet.org.
- Keep `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` current before running the release script. If the public API changed, refresh the baselines and keep `PublicApiSnapshotTests` green first.
- Keep durable documentation free of branch, commit, deployment, point-in-time validation, test-count, package-count, exact-latest-version, and unfinished-work status. Put release history in the changelog and review outcomes in verification artifacts or pull requests.
