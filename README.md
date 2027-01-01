# Incursa.OpenAI.Codex

[![NuGet version](https://img.shields.io/nuget/v/Incursa.OpenAI.Codex)](https://www.nuget.org/packages/Incursa.OpenAI.Codex/)
[![NuGet downloads for Incursa.OpenAI.Codex](https://img.shields.io/nuget/dt/Incursa.OpenAI.Codex)](https://www.nuget.org/packages/Incursa.OpenAI.Codex/)

`Incursa.OpenAI.Codex` is an async-only .NET client for the local Codex runtime. It launches the `codex` executable as a subprocess, so the machine running your app must already have Codex installed and authenticated.

[Codex Telegram](https://github.com/incursa/codex-telegram) uses this client to keep a conversation going across messages. Its [runtime adapter](https://github.com/incursa/codex-telegram/blob/main/src/Incursa.Codex.Telegram/Services/CodexRuntimeClient.cs) shows how to start a thread, resume it by ID, or fork it to explore a different approach.

The packages target .NET 10 (`net10.0`). Install the core package in an
application that has the local Codex CLI installed and authenticated:

```powershell
dotnet add package Incursa.OpenAI.Codex
```

The SDK uses the local executable. `CodexClientOptions.ApiKey` and
`CodexClientOptions.BaseUrl` are forwarded to that process; they do not replace
the CLI or provide direct hosted API access. Use
`CodexClientOptions.CodexPathOverride` when `codex` is not on `PATH`.

Source documentation lives in `docs/` and is mirrored into `incursa-docs` for publication. Edit the source repository docs only; do not edit the mirrored output.

## Client features

Incursa has processed more than 10,000 Codex messages in its own automation while refining how the SDK manages subprocesses, streams events, and handles failures.

- [`CodexClient`](src/Incursa.OpenAI.Codex/CodexClient.cs) for starting and managing Codex conversations
- [`CodexThread`](src/Incursa.OpenAI.Codex/CodexClient.cs) and [`CodexTurn`](src/Incursa.OpenAI.Codex/CodexClient.cs) for stateful and turn-level control
- typed inputs, events, results, options, and exceptions such as [`CodexClientOptions`](src/Incursa.OpenAI.Codex/Options.cs), [`CodexThreadOptions`](src/Incursa.OpenAI.Codex/Options.cs), [`CodexTurnOptions`](src/Incursa.OpenAI.Codex/Options.cs), [`CodexInputItem`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexThreadEvent`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexThreadItem`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexRunResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadSnapshot`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountReadResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountRateLimitsResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeCapabilities`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeMetadata`](src/Incursa.OpenAI.Codex/CoreTypes.cs), and [`CodexException`](src/Incursa.OpenAI.Codex/Exceptions.cs)
- [saved thread management](src/Incursa.OpenAI.Codex/ThreadManagement.cs), including local tags, paged turns, revision-checked read state, rename and confirmed deletion
- [typed structured output](src/Incursa.OpenAI.Codex/TurnResults.cs), text streaming, token cost estimates and mid-turn model selection
- [thread-scoped functions](src/Incursa.OpenAI.Codex/CodexTools.cs), user questions, MCP prompts and MCP server discovery on AppServer
- an optional DI companion package, [`Incursa.OpenAI.Codex.Extensions`](src/Incursa.OpenAI.Codex.Extensions/README.md), for `IServiceCollection` registration

## When To Use This SDK

Use this SDK when you want a C# wrapper around the local Codex CLI and its thread or turn APIs.

- Good fit: repo-aware automation, server-side orchestration, and workflows that delegate work to a local Codex install.
- Use the OpenAI SDK when you want direct API calls from .NET.
- Use [ChatKit for .NET](https://github.com/incursa/chatkit-dotnet) to host ChatKit endpoints in ASP.NET Core.
- Use [Agents for .NET](https://github.com/incursa/openai-agents-dotnet) to coordinate agents, tools, and handoffs with the OpenAI Responses API.
- `CodexClientOptions.ApiKey` and `CodexClientOptions.BaseUrl` are forwarded to the Codex subprocess; they do not remove the local Codex installation requirement.
- If you want a no-throw preflight for the local executable, call `await client.IsCodexAvailableAsync()` before `InitializeAsync()` or any turn operation.

## Start Here

The smallest useful call is a thread plus a single prompt:

```csharp
using Incursa.OpenAI.Codex;

await using var client = new CodexClient();

CodexThread thread = await client.StartThreadAsync(new CodexThreadOptions
{
    SkipGitRepoCheck = true,
});

CodexRunResult result = await thread.RunAsync("Say hello from Codex in one sentence.");
Console.WriteLine(result.FinalResponse);
```

That example assumes the Codex runtime is installed locally and can authenticate through the environment or [`CodexClientOptions`](src/Incursa.OpenAI.Codex/Options.cs) forwarded to the subprocess.
`CodexRunResult.FinalResponse` can be `null` when a turn completes with commentary only and never emits a final-answer or phase-less assistant message.

If you need DI, install [`Incursa.OpenAI.Codex.Extensions`](src/Incursa.OpenAI.Codex.Extensions/README.md) and register [`CodexClient`](src/Incursa.OpenAI.Codex/CodexClient.cs) with [`AddCodex(...)`](src/Incursa.OpenAI.Codex.Extensions/CodexServiceCollectionExtensions.cs).

## Validation

Use these commands from the repository root:

```powershell
dotnet restore Incursa.OpenAI.Codex.slnx
dotnet build Incursa.OpenAI.Codex.slnx -c Release --no-restore
dotnet test Incursa.OpenAI.Codex.slnx -c Release --no-build -v minimal
dotnet pack src/Incursa.OpenAI.Codex/Incursa.OpenAI.Codex.csproj -c Release --no-build --output artifacts/packages /p:ContinuousIntegrationBuild=true
dotnet pack src/Incursa.OpenAI.Codex.Extensions/Incursa.OpenAI.Codex.Extensions.csproj -c Release --no-build --output artifacts/packages /p:ContinuousIntegrationBuild=true
git diff --check
```

See [`docs/maintainer-readiness.md`](docs/maintainer-readiness.md) for the focused test matrix, live-test opt-in commands, and release-floor details.

## Which Backend Should I Use?

The [`CodexClientOptions`](src/Incursa.OpenAI.Codex/Options.cs) type controls the runtime backend through its `BackendSelection` property.

| Backend | Use it when | Good for | Not available |
| --- | --- | --- | --- |
| [`AppServer`](src/Incursa.OpenAI.Codex/Enums.cs) | you need the richer conversation surface | thread lifecycle, thread goals, model listing, account login/read/logout, account rate-limit reads, thread read/resume/fork/archive/unarchive, turn steering, turn interruption | N/A |
| [`Exec`](src/Incursa.OpenAI.Codex/Enums.cs) | you only need the CLI-backed run/stream path | quick one-shot prompts and streaming responses | thread lifecycle management, thread goals, model listing, account login/read/logout, account rate-limit reads, turn steering, turn interruption |

The package currently defaults to [`AppServer`](src/Incursa.OpenAI.Codex/Enums.cs).

At the transport level:

- [`AppServer`](src/Incursa.OpenAI.Codex/Enums.cs) maps to `codex app-server --listen stdio://`
- [`Exec`](src/Incursa.OpenAI.Codex/Enums.cs) maps to `codex exec --experimental-json`

## What Is In The SDK?

The main public surfaces are:

- [`CodexClient`](src/Incursa.OpenAI.Codex/CodexClient.cs): root entry point, async-only, `IAsyncDisposable`, `ObserveEventsAsync()` for the client-wide raw runtime event stream, account login/read/logout methods, `GetAccountRateLimitsAsync()` for app-server rate-limit windows, and `IsCodexAvailableAsync()` for an executable preflight
- [`CodexThread`](src/Incursa.OpenAI.Codex/CodexClient.cs): stateful conversation handle with `RunAsync`, `RunStreamedAsync`, `StartTurnAsync`, `ReadAsync`, `SetNameAsync`, `CompactAsync`, `GetGoalAsync`, `SetGoalAsync`, `SetGoalStatusAsync`, and `ClearGoalAsync`
- [`CodexTurn`](src/Incursa.OpenAI.Codex/CodexClient.cs): single-turn handle with `StreamAsync`, `StreamNormalizedAsync`, `ObserveEventsAsync`, `ObserveNormalizedEventsAsync`, `RunAsync`, `RunToResultAsync`, `SteerAsync`, and `InterruptAsync`
- [`CodexClientOptions`](src/Incursa.OpenAI.Codex/Options.cs), [`CodexThreadOptions`](src/Incursa.OpenAI.Codex/Options.cs), [`CodexTurnOptions`](src/Incursa.OpenAI.Codex/Options.cs): runtime, thread, and turn configuration
- [`CodexInputItem`](src/Incursa.OpenAI.Codex/ConversationTypes.cs) and derived types such as [`CodexTextInput`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexImageInput`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexLocalImageInput`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexSkillInput`](src/Incursa.OpenAI.Codex/ConversationTypes.cs), and [`CodexMentionInput`](src/Incursa.OpenAI.Codex/ConversationTypes.cs)
- [`CodexThreadEvent`](src/Incursa.OpenAI.Codex/ConversationTypes.cs) and [`CodexThreadItem`](src/Incursa.OpenAI.Codex/ConversationTypes.cs) hierarchies for raw streamed runtime data, including [`CodexTurnPlanUpdatedEvent`](src/Incursa.OpenAI.Codex/ConversationTypes.cs) for structured plan updates and [`CodexAccountRateLimitsUpdatedEvent`](src/Incursa.OpenAI.Codex/ConversationTypes.cs) when the app-server pushes a rate-limit update
- [`CodexTurnEvent`](src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs), [`CodexTurnResult`](src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs), and [`CodexTurnTerminalState`](src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs) for normalized turn output, final-response capture, terminal-event detection, and stream-ended-without-terminal diagnostics
- [`CodexRunResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadGoal`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadSnapshot`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountReadResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountRateLimitsResult`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeCapabilities`](src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeMetadata`](src/Incursa.OpenAI.Codex/CoreTypes.cs), and [`CodexException`](src/Incursa.OpenAI.Codex/Exceptions.cs) types for result handling and diagnostics. `CodexRunResult.FinalResponse` stays nullable for commentary-only turns.

For UI and delivery clients, use `CodexClient.ObserveEventsAsync()` as the exhaustive raw event channel across the client, and use `CodexTurn.ObserveEventsAsync()` or `CodexTurn.ObserveNormalizedEventsAsync()` when a caller needs replayed turn-scoped fan-out. Consumers that want Rx-style operators can layer `System.Reactive` over these `IObservable<T>` surfaces without the core package taking a dependency on it. Prefer `CodexTurn.StreamNormalizedAsync()` or `CodexTurn.RunToResultAsync()` when you need reliable turn closeout. `CodexTurnResult.TerminalEventSeen` distinguishes a real Codex terminal event from a stream that ended without `turn.completed` or `turn.failed`, and `FinalResponseSource` records whether the final answer came from the terminal event, a completed item, or accumulated assistant deltas.

Set `CodexThreadOptions.ServiceTier` or `CodexTurnOptions.ServiceTier` to `CodexServiceTier.Fast` to request upstream Fast mode. The SDK sends the current Codex request value, `priority`, while preserving the public `Fast` enum name.

The current app-server v2 protocol represents thread approval modes as strings
and granular approval fields in snake_case. It represents simple thread sandbox
access as `read-only`, `workspace-write`, or `danger-full-access`. Workspace
network access, additional directories, and writable roots are carried through
the `config.sandbox_workspace_write` object. For new app-server integrations,
use `Never`, `OnRequest`, or `Untrusted`; `OnFailure` remains a legacy enum
value for source compatibility. Current app-server v2 rejects it, while the
exec backend can pass it through when the installed Codex runtime accepts that
CLI value.

## Samples

The runnable sample in `samples/Incursa.OpenAI.Codex.Sample` demonstrates:

- `quickstart`
- `streaming`
- `structured-output`
- `image-input`
- `error-handling`
- `turn-controls`

See [`samples/Incursa.OpenAI.Codex.Sample/README.md`](samples/Incursa.OpenAI.Codex.Sample/README.md) for the sample overview and [`docs/sample-modes.md`](docs/sample-modes.md) for the mode-by-mode commands.

## Release And Versioning

- Local builds use the default version in `Directory.Build.props`. Main CI builds both comparison packages at the highest merged stable version so the shared workflow can compare their compiled APIs with NuGet.org.
- The shared workflow selects the automatic release version. Use [`scripts/release.ps1 -Plan`](scripts/release.ps1) to preview manual qualification from the shipped API baselines.
- Public API compatibility is tracked through `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` in each package project.
- See [`docs/maintainer-readiness.md`](docs/maintainer-readiness.md) for the release and pack flow.

## Deeper Docs

- [`docs/usage-guide.md`](docs/usage-guide.md)
- [`docs/sample-modes.md`](docs/sample-modes.md)
- [`samples/Incursa.OpenAI.Codex.Sample/README.md`](samples/Incursa.OpenAI.Codex.Sample/README.md)
- [`src/Incursa.OpenAI.Codex/README.md`](src/Incursa.OpenAI.Codex/README.md)
- [`src/Incursa.OpenAI.Codex.Extensions/README.md`](src/Incursa.OpenAI.Codex.Extensions/README.md)
- [`docs/maintainer-readiness.md`](docs/maintainer-readiness.md)
- [`tests/Incursa.OpenAI.Codex.Tests/README.md`](tests/Incursa.OpenAI.Codex.Tests/README.md)
- [`fuzz/README.md`](fuzz/README.md)
- [`benchmarks/README.md`](benchmarks/README.md)
- [`quality/testing-intent.yaml`](quality/testing-intent.yaml)

## Contributing And Security

- Read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.
- Contributions are accepted under [CONTRIBUTOR-AGREEMENT.md](CONTRIBUTOR-AGREEMENT.md).
- Follow [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) in project spaces.
- Report vulnerabilities through [SECURITY.md](SECURITY.md), not public issues.
- Do not commit secrets, local auth state, private transcripts, or repository paths from private worktrees.

## Documentation Ownership

- `docs/` is the source-authored documentation tree for this repository.
- Mirrored content in `incursa-docs` is generated from the source tree and should not be edited directly.
- Package-level consumer notes live under `src/<PackageName>/` and are part of the source documentation set.

## Known Gaps

- Live behavior depends on the installed `codex` executable, local Codex authentication, and upstream runtime behavior.
- `Exec` intentionally lacks app-server-only lifecycle and control capabilities.
- Upstream Python and TypeScript Codex SDK behavior informs the high-level client, thread, turn, external-message, configuration, and protocol surfaces. Generated-schema parity is not a package claim. See the [`upstream parity policy`](quality/upstream-parity-gaps.md).
- Operational boundaries and release checks are documented in [`docs/maintainer-readiness.md`](docs/maintainer-readiness.md).

## License

This repository is licensed under Apache 2.0. See `LICENSE`.
