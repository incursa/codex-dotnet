---
title: "Maintainer Readiness"
---

# Maintainer Readiness

This guide is for maintainers and operators validating `codex-dotnet` from a local checkout. It does not rely on GitHub Actions as proof.

## Repository Purpose

`codex-dotnet` provides .NET packages for driving a local Codex runtime from .NET applications. The SDK owns typed .NET contracts, transport orchestration, result handling, and package integration around the local `codex` executable. It does not replace the OpenAI SDK for direct API calls, ChatKit for hosted chat UI, or the Agents SDK for higher-level agent orchestration.

The machine running an application that uses this SDK must have Codex installed and authenticated separately.

Both packages target .NET 10 (`net10.0`). A consumer install starts with
`dotnet add package Incursa.OpenAI.Codex`; the optional DI package is
`Incursa.OpenAI.Codex.Extensions`. The package README is embedded in each
NuGet package, and the Release pack includes the generated XML documentation
alongside the `net10.0` assembly.

## Package and Service Boundaries

- `src/Incursa.OpenAI.Codex`: core package. It exposes `CodexClient`, `CodexThread`, `CodexTurn`, typed options, input records, event records, result records, runtime metadata, capability models, and Codex-specific exceptions.
- `src/Incursa.OpenAI.Codex.Extensions`: optional package. It contains `IServiceCollection` registration and configuration binding helpers only.
- `samples/Incursa.OpenAI.Codex.Sample`: runnable local sample app for direct client creation, DI creation, streaming, structured output, image input, error handling, and turn controls.
- `tests/Incursa.OpenAI.Codex.Tests`: xUnit suite for protocol mapping, transports, lifecycle behavior, public API snapshots, DI registration, diagnostics, sample behavior, property tests, and opt-in live Codex smoke tests.
- `fuzz`: SharpFuzz harness for JSON-heavy serialization and event parsing paths.
- `benchmarks`: BenchmarkDotNet suites for permanent protocol benchmarks.
- `specs`: repository-native requirements, architecture records, verification records, and traceability.
- `quality`: local quality intent plus upstream Python and TypeScript Codex SDK parity state.

The SDK is a local subprocess/client library. It does not provide a hosted service and does not own Codex account provisioning, Codex authentication, OpenAI billing, or remote runtime deployment.

## Architecture and Runtime Flow

The root runtime object is `CodexClient`. It owns backend selection, process or connection lifetime, runtime metadata, capability discovery, and disposal. Callers create or resume `CodexThread` instances from the client, then run work through thread-level helpers or explicit `CodexTurn` handles.

`AppServer` is the default backend. It launches `codex app-server --listen stdio://` and talks JSON-RPC over stdio. Use it for stateful thread lifecycle operations, model listing, account rate limits, turn steering, interruption, rollback, metadata updates, shell commands, goals, and realtime notifications.

`Exec` is the compatibility backend. It launches `codex exec --experimental-json` for run and streamed run flows. It does not support the full thread lifecycle or app-server-only operations. Capability checks should fail with typed SDK exceptions instead of leaking transport internals.

The high-level flow is:

1. Construct `CodexClientOptions`.
2. Create `CodexClient`.
3. Optionally call `InitializeAsync()` to force runtime startup and capability discovery.
4. Start or resume a `CodexThread`.
5. Run a prompt with `RunAsync`, consume raw events with `RunStreamedAsync`, or create a `CodexTurn` for streaming, observation, steering, interruption, or detailed turn results.
6. Dispose the client with `await using` or `DisposeAsync()` so the subprocess or connection is closed.

Architecture details are recorded in `specs/architecture/codex-sdk/ARC-CODEX-SDK-0001.md` and `specs/architecture/codex-sdk/ARC-CODEX-SDK-0002.md`.

## Observable and Event Surfaces

Use `CodexClient.ObserveEventsAsync()` when a client needs the exhaustive raw runtime event stream for the underlying Codex process or connection.

Use turn-scoped APIs when a caller needs one turn:

- `CodexTurn.StreamAsync()` yields raw `CodexThreadEvent` values for one active turn.
- `CodexTurn.StreamNormalizedAsync()` yields normalized `CodexTurnEvent` values for UI and operator display.
- `CodexTurn.ObserveEventsAsync()` exposes replayed turn-scoped raw events for multiple subscribers.
- `CodexTurn.ObserveNormalizedEventsAsync()` exposes replayed turn-scoped normalized events for multiple subscribers.
- `CodexTurn.RunToResultAsync()` returns `CodexTurnResult`, including terminal-state diagnostics.

The core package intentionally exposes `IObservable<T>` without taking a `System.Reactive` dependency. Applications can add Rx operators in their own projects.

When interpreting completion, prefer `CodexTurnResult.TerminalEventSeen`, `TerminalEventType`, `TerminalState`, `FinalResponseText`, and `FinalResponseSource` over silence or stream closure. `FinalResponseSource` records whether the final response came from a terminal event, a completed item, or accumulated assistant deltas.

## Minimal Usage

Install the core package in an application that already has a local Codex runtime available:

```powershell
dotnet add package Incursa.OpenAI.Codex
```

Minimal direct-client flow:

```csharp
await using var client = new CodexClient();
CodexThread thread = await client.StartThreadAsync();
CodexRunResult result = await thread.RunAsync("Summarize this repository in three bullets.");

Console.WriteLine(result.FinalResponse);
```

Run the sample app from this repository:

```powershell
dotnet run --project samples/Incursa.OpenAI.Codex.Sample/Incursa.OpenAI.Codex.Sample.csproj -- --help
dotnet run --project samples/Incursa.OpenAI.Codex.Sample/Incursa.OpenAI.Codex.Sample.csproj -- --mode quickstart --prompt "Summarize this repository."
dotnet run --project samples/Incursa.OpenAI.Codex.Sample/Incursa.OpenAI.Codex.Sample.csproj -- --mode streaming --prompt "List the major package surfaces."
dotnet run --project samples/Incursa.OpenAI.Codex.Sample/Incursa.OpenAI.Codex.Sample.csproj -- --mode error-handling --backend exec --prompt "Explain capability differences."
```

See `docs/sample-modes.md` for every sample mode.

## Local Validation

Run these commands from the repository root:

```powershell
dotnet restore Incursa.OpenAI.Codex.slnx
dotnet build Incursa.OpenAI.Codex.slnx -c Release --no-restore
dotnet test Incursa.OpenAI.Codex.slnx -c Release --no-build -v minimal
dotnet pack src/Incursa.OpenAI.Codex/Incursa.OpenAI.Codex.csproj -c Release --no-build --output artifacts/packages /p:ContinuousIntegrationBuild=true
dotnet pack src/Incursa.OpenAI.Codex.Extensions/Incursa.OpenAI.Codex.Extensions.csproj -c Release --no-build --output artifacts/packages /p:ContinuousIntegrationBuild=true
git diff --check
```

Run focused tests while iterating:

```powershell
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --no-build --filter FullyQualifiedName~CodexTurnOutcomeTests
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --no-build --filter FullyQualifiedName~CodexAppServerTransportTests
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --no-build --filter FullyQualifiedName~PublicApiSnapshotTests
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~CodexSdkParitySurfaceTests|FullyQualifiedName~CodexRuntimeBehaviorTests|FullyQualifiedName~CodexProtocolTests|FullyQualifiedName~CodexAppServerTransportTests"
```

The current automated Release evidence (2026-10-03) is 363 passing tests, with
zero warnings and zero errors in the Release build. A separate live run passed
all 8 opt-in tests (zero failures, zero skips) against Codex CLI 0.160 on
Windows, covering app-server and exec flows including structured output, image
input, steering, read/resume, and streaming. Record any later regression-fix
run counts alongside this baseline; automated and live gates are reported
separately.

Live Codex tests are opt-in because they require the local Codex executable and local authentication:

```powershell
$env:CODEX_LIVE_TESTS = '1'
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --filter FullyQualifiedName~CodexLiveIntegrationTests
Remove-Item Env:CODEX_LIVE_TESTS
```

Use local tools for optional fuzzing or mutation work:

```powershell
dotnet tool restore
dotnet build fuzz/Incursa.OpenAI.Codex.Fuzz.csproj -c Release
dotnet run -c Release --project benchmarks/Incursa.OpenAI.Codex.Benchmarks.csproj -- --job Dry
```

## Release and Versioning

After successful push CI on protected main, the release workflow compares package inputs
with the last stable tag. A documentation or parity report change alone does not start
a release. Pending package changes remain eligible until a verified release is tagged.

Forks and pull requests can build and test with read-only permissions. Only
push CI on this public repository's protected main can retain comparison
packages. The release workflow accepts an initial successful CI push for the
current revision, a scheduled check or a fresh manual dispatch. A CI rerun
can refresh packages for the next scheduled check. It cannot trigger a
release directly. Qualification also requires signed releases to be enabled
and exactly one of signing only or signing with public distribution.

Main push CI fetches the full tag history. `scripts/release.ps1 -ComparisonVersion`
selects the highest merged stable three-part version. CI uses that version for
both packages, including the extension's dependency on the core library.
This keeps assembly versions aligned with the published baseline during API
comparison. Comparison packages are for analysis only.

The shared workflow compares the compiled APIs with NuGet.org and chooses the
release version. For manual qualification, `scripts/release.ps1 -Plan` compares
the shipped API text against the same tag. Check any discrepancy before
requesting publication. Qualification restores, builds and packs the tested
revision with the final requested version. No version commit or separate
release pull request is required.

The workflow requests one central review for signing and public distribution.
Review the source revision, both package identities, version and NuGet.org destination
together. Approve only the current candidate if another change landed while waiting.

The scheduled check downloads both published packages from NuGet.org, verifies
the signing certificate, and matches the package identities, version and repository
commit to a successful publication request. It creates an annotated tag on that
commit and generates GitHub release notes. A later merge cannot move the tag.
The check runs every 15 minutes and can also be started from **Release signed packages**.

If only one package appears, check the central publication receipt and recover the
missing package through the approved publication workflow. Never overwrite a tag or
upload packages directly. A failed or rejected request is not automatically resubmitted
for the same commit and version. After resolving the cause, start a fresh qualification
on protected main with the calculated version and the public promotion option.
The tagging job uses the repository-specific deploy key in the main-only
`release-tags` environment. Review new deploy keys before adding them because
the creation rule applies to all deploy keys. Keep tag updates and deletions restricted.
For certificate rotation, update the expected author fingerprint in the shared release workflow after verifying the replacement with the signing service.

If public API changes are intentional, update the public API baselines first:

```powershell
$env:UPDATE_PUBLIC_API_BASELINES = '1'
dotnet test tests/Incursa.OpenAI.Codex.Tests/Incursa.OpenAI.Codex.Tests.csproj -c Release --filter FullyQualifiedName~PublicApiSnapshotTests
Remove-Item Env:UPDATE_PUBLIC_API_BASELINES
```

### Signed NuGet packages

After packing both Release projects into
`artifacts/packages`, run `python3 -I -B scripts/test-signing-handoff.py`.
The check builds temporary archives for both signing modes and uses local
artifact responses to exercise the producer guard. It cannot request signatures,
publish packages or authorize a release.

The two libraries form one release. Each first-party DLL must be signed and
verified before its containing package is signed. Manual dispatch requires a
fresh protected main run, signed releases enabled and exactly one signing mode.
The workflow prepares an attested candidate and verifies both packages.
Central intake binds the current protected revision and version to the approved
inside-out signing profile. Never submit the libraries for package-only signing.
The central workflow collects eligible requests after the producer succeeds.
Review signing and NuGet.org publication together. Never push packages or symbols directly.

When updating the signing policy, take both guard modules from the same
reviewed revision and include only the ownership record for this repository.
Verify the policy checksums, canonical profile digest, workflow and package
identities together. The attested archive must pass readback against that
profile before the workflow reports a handoff or admits a promotion for review.
Central authorization must cover the exact source revision, version and profile.

## Security and Credentials

Treat the host application as the access boundary. The SDK can pass local prompts, repository paths, command output, environment-derived settings, and streamed Codex events through application code.

Required practices:

- Install and authenticate Codex for the account and permission scope intended for the host application.
- Use the narrowest practical working directory for automated runs.
- Review sandbox and approval settings before running against sensitive repositories.
- Keep `CodexClientOptions.ApiKey`, environment variables, local Codex auth state, private transcripts, local repository paths, and sample output out of source control.
- Do not log raw events, prompts, patches, command output, screenshots, or transcripts from private repositories unless the destination is approved for that data.
- Use `SECURITY.md` for vulnerability reporting instructions.

## Traceability and Parity

Requirements live under `specs/requirements/codex-sdk`. Architecture records live under `specs/architecture/codex-sdk`. Verification records live under `specs/verification/codex-sdk`. The primary requirement-to-code-and-test map is `specs/requirements/codex-sdk/TRACEABILITY.md`.

Upstream Python and TypeScript Codex SDK parity state is recorded in
`quality/upstream-parity.json` and summarized in
`quality/upstream-parity-gaps.md`. The parity process covers the high-level
client, thread, and turn surfaces plus the implemented external-message,
configuration, reasoning, service-tier, source-attribution, section-filter, and
thread-history behavior. It retains the generated low-level schema breadth and
personality compatibility semantics as explicit limitations. Rerun
`scripts/Invoke-UpstreamParityReview.ps1` when upstream parity is the work item;
do not treat a prior parity result as proof that a later upstream revision has no
gaps.

## Supported surfaces and operational boundaries

Stable surfaces:

- Core async client, thread, turn, typed input, typed event, result, metadata, capability, and exception models.
- App-server backend for full thread and turn-control flows.
- Exec backend for simpler run and streamed run flows.
- DI registration through the extensions package.
- Public API baseline governance and package metadata for NuGet packing.
- Repository-native requirements, architecture records, verification records, and traceability.

Known gaps and maintenance risks:

- Live behavior depends on the installed `codex` executable, local Codex authentication, local sandbox settings, and upstream runtime behavior.
- Live smoke tests are skipped unless `CODEX_LIVE_TESTS=1` is explicitly set.
- Upstream Codex SDK parity must be refreshed when Python or TypeScript SDK behavior changes.
- `Exec` intentionally lacks app-server-only lifecycle and control capabilities.

Run `pwsh -NoProfile -File scripts/Test-UpstreamParityReview.ps1` to exercise the upstream comparison with temporary Git history. The fixture checks both the default report location and an explicit output directory without changing tracked reports.

The API snapshot tests require both checked-in baseline files. Restore missing files from source control. Use `UPDATE_PUBLIC_API_BASELINES=1` only for an intentional refresh of the shipped snapshots, then review the resulting diff with the variable unset.

Before a release candidate, maintainers should have a clean local build, test, pack, and `git diff --check` result, plus explicit notes about any skipped live Codex checks.
