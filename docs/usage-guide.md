---
title: "Usage Guide"
---

# Usage Guide

`Incursa.OpenAI.Codex` is an async-only .NET client for the local Codex runtime. It launches the `codex` executable as a subprocess, so the machine running your app must already have Codex installed and authenticated.

The package targets .NET 10 (`net10.0`). Install it with:

```powershell
dotnet add package Incursa.OpenAI.Codex
```

Install and authenticate the Codex CLI separately. The SDK can use an explicit
executable path through `CodexClientOptions.CodexPathOverride`; `ApiKey` and
`BaseUrl` are forwarded to that local process. They do not replace the CLI.

Use this SDK when you want a C# wrapper around the local Codex CLI and its thread or turn APIs. Use the OpenAI SDK when you want direct API calls from .NET, ChatKit when you want a hosted chat UI surface, and the Agents SDK when you want higher-level agent orchestration.

It is built around three pieces:

- a root client such as [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs) for starting and managing Codex conversations
- stateful thread and turn handles such as [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs) and [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs) for long-lived workflows
- typed inputs, events, results, and errors such as [`CodexInputItem`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexThreadEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexThreadItem`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexRunResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadSnapshot`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountReadResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountRateLimitsResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeCapabilities`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeMetadata`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), and [`CodexException`](../src/Incursa.OpenAI.Codex/Exceptions.cs) so callers do not need to parse raw runtime output

## Hello World

The smallest useful call starts a thread, sends one prompt, and prints the final response.

It uses [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs) to create the runtime and [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs) to run the prompt.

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

`CodexRunResult.FinalResponse` can be `null` when the turn completes without a final-answer or phase-less assistant message item.

If you want the thread to run in a specific location, set `CodexThreadOptions.WorkingDirectory`.

If you want a no-throw preflight for the local executable, call `await client.IsCodexAvailableAsync()` before `InitializeAsync()` or any turn operation.

Some newer options require Codex runtime 0.151.0 or newer. Set
`CodexClientOptions.RequireCompatibleRuntime` to make an unknown or older
app-server fail immediately when a gated option is used. Leave it `false` to
keep the request running and inspect `CodexClient.RuntimeCompatibilityDiagnostic`
for the compatibility message.

## Backend Choice

The [`CodexClientOptions`](../src/Incursa.OpenAI.Codex/Options.cs) type controls which runtime backend is used through its `BackendSelection` property.
If you need Plan mode to use a different default reasoning effort, set `CodexClientOptions.PlanMode.ReasoningEffort`; it serializes to `plan_mode_reasoning_effort` in Codex config.

| Backend | Best for | Supports | Does not support |
| --- | --- | --- | --- |
| [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs) | agents, UIs, and any workflow that needs persistent thread state | thread lifecycle, thread goals, model listing, account login/read/logout, account rate-limit reads, read/resume/fork/archive/unarchive, turn steering, turn interruption | N/A |
| [`Exec`](../src/Incursa.OpenAI.Codex/Enums.cs) | the smallest possible prompt-in, response-out integration | `RunAsync` and `RunStreamedAsync` style flows | thread management, thread goals, model listing, account login/read/logout, account rate-limit reads, turn steering, turn interruption |

The package currently defaults to [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs).

Both backend modes still depend on the local `codex` executable.

At the transport level:

- [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs) maps to `codex app-server --listen stdio://`
- [`Exec`](../src/Incursa.OpenAI.Codex/Enums.cs) maps to `codex exec --experimental-json`

### Current app-server option shapes

Current app-server v2 thread requests use a string approval mode and a string
sandbox mode. For example:

```csharp
await using var client = new CodexClient();
CodexThread thread = await client.StartThreadAsync(new CodexThreadOptions
{
    ApprovalPolicy = new CodexApprovalModePolicy(CodexApprovalMode.OnRequest),
    Sandbox = new CodexWorkspaceWriteSandboxPolicy
    {
        NetworkAccess = true,
    },
});
```

The thread request serializes these values as `approvalPolicy: "on-request"`
and `sandbox: "workspace-write"`. Workspace network access, additional
directories, and writable roots are serialized under
`config.sandbox_workspace_write` using the current snake_case fields. External
sandbox policies remain turn-level only. Turn-level `SandboxPolicy` continues
to carry the richer policy shape where the runtime supports it.

Use `Never`, `OnRequest`, or `Untrusted` for new app-server integrations.
Current app-server v2 rejects `OnFailure`; the enum remains for source
compatibility, and the exec backend can pass it through when the installed
Codex runtime accepts that CLI value.

For the exec backend, configuration precedence is client structured config,
client raw overrides, thread structured config, then typed options. Later
values replace earlier values for the same setting.

## Common Use Cases

- One-shot answer: call [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`RunAsync(string)`
- Streaming UI: call [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`ObserveEventsAsync()` when you need the exhaustive client-wide raw event channel; call [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`RunStreamedAsync(string)` or [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`StreamAsync()` when you need raw events for one turn; call [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`StreamNormalizedAsync()` when the UI needs stable event categories; use [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`ObserveEventsAsync()` or `ObserveNormalizedEventsAsync()` when multiple subscribers need to filter, buffer, or independently project the same turn stream
- Turn diagnostics: call [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`RunToResultAsync()` to retrieve terminal-event state, final-response source, output counts, artifacts, and stream-ended-without-terminal diagnostics
- Structured output: pass [`CodexTurnOptions`](../src/Incursa.OpenAI.Codex/Options.cs).`OutputSchema`
- Multimodal prompts: add [`CodexImageInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) or [`CodexLocalImageInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs)
- Fast mode: set [`CodexThreadOptions`](../src/Incursa.OpenAI.Codex/Options.cs).`ServiceTier` or [`CodexTurnOptions`](../src/Incursa.OpenAI.Codex/Options.cs).`ServiceTier` to [`CodexServiceTier`](../src/Incursa.OpenAI.Codex/Enums.cs).`Fast`; the SDK sends Codex's current `priority` request value
- Structured plan updates: handle [`CodexTurnPlanUpdatedEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) from [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`StreamAsync()` when the app-server pushes `turn/plan/updated`
- Account rate-limit display: call [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`GetAccountRateLimitsAsync()` on the [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs) backend
- Account rate-limit updates: handle [`CodexAccountRateLimitsUpdatedEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) from [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`ObserveEventsAsync()` or from an active [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`StreamAsync()` when Codex pushes `account/rateLimits/updated`
- Thread goals: call [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`GetGoalAsync`, `SetGoalAsync`, `SetGoalStatusAsync`, or `ClearGoalAsync` on the [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs) backend
- Long-lived agent sessions: use [`AppServer`](../src/Incursa.OpenAI.Codex/Enums.cs) plus [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`ReadAsync`, `SetNameAsync`, `CompactAsync`, [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`SteerAsync`, and [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs).`InterruptAsync`
- Hosted apps: register the client through [`Incursa.OpenAI.Codex.Extensions`](../src/Incursa.OpenAI.Codex.Extensions/README.md)

## Saved conversations

Use AppServer to browse saved threads. `IncludedThreadIds`, `ExcludedThreadIds`,
`CurrentAccountOnly`, `Originators` and `SearchTerm` narrow a page. Omitting
`SectionId` leaves the filter unset. Setting it to `null` selects unsectioned
threads. Reuse the same filters with the next page token.

```csharp
var page = await client.ListThreadsAsync(new CodexThreadListOptions { CurrentAccountOnly = true });
if (page.Threads.FirstOrDefault() is { } saved)
{
    client.ThreadTags.Set(saved.Id, "review");
    await client.SetThreadNameAsync(saved.Id, "Review notes");
    var history = await client.ListThreadTurnsAsync(saved.Id);
    Console.WriteLine(history.Turns.Count);
}
```

Tags are case-sensitive and local to this client. Use `ThreadTags.Find("review", page)`
to filter one page or `ThreadTags.Find("review")` to search local identifiers. `UpdateThreadReadStateAsync` takes the expected revision so
a stale read cannot overwrite a later update. Archive threads for reversible
removal. Only pass `confirm: true` to `DeleteThreadAsync` after confirming permanent
deletion of the conversation and its descendants.

## Context and turn control

`QueueContextAsync` prepends trusted user text to the next turn on that handle.
Keep untrusted content out of this queue. Use `AddContextAsync` on an idle
AppServer thread for standalone tool output without starting inference.
`BaseInstructions` and `DeveloperInstructions` configure the thread.
AppServer preserves the order of structured inputs, including when steering.

```csharp
await thread.QueueContextAsync("Focus on the public API.");
var turn = await thread.StartTurnAsync("Review these changes.");
await foreach (string delta in turn.StreamTextAsync())
{
    Console.Write(delta);
}
var result = await turn.RunAsync();
Console.WriteLine(result.Diff);
```

While the turn is running, `SetModelAsync(model)` requests a model change for
later steps and returns false when the target is unavailable. Use
`UpdateSettingsAsync` to change the active turn's effort, reasoning summary,
reviewer or tier. Send a `CodexSteerRequest` to include a message ID, metadata
and context. Both start and steer accept `AdditionalContext` by source.
Entries default to untrusted. Reserve `Application = true` for host instructions.
An empty context map clears the previous selection. `SteerAsync` and
`InterruptAsync` control the same turn. An omitted `ServiceTier` leaves the
persistent setting alone. Explicit `null` clears it. Use `ServiceTierForTurn`
for one turn. `StreamTextAsync` and `RunAsync` throw `CodexTurnFailedException`
on failure. Inspect `Error` for the provider classification. Use `RunToResultAsync`
for detailed terminal and delivery state. Partial answers and commentary are
excluded from final answer selection. `GetDisplayText` projects item text and
supports a redaction callback. Treat raw events as sensitive.

## Structured results and cost

```csharp
var answer = await thread.RunStructuredAsync<Review>("Summarize the main issue.");
Console.WriteLine(answer.Output.Summary);

public sealed record Review(string Summary, bool NeedsAttention);
```

The default serializer uses web naming and requires constructor arguments.
Supply `serializerOptions` for a different mapping. A custom `OutputSchema`
is sent to the runtime. Local parsing uses System.Text.Json. A `repair` callback
can return replacement JSON once, without starting another turn. `Run` retains
the original text on both success and `CodexOutputParseException`.
For estimates, supply your own per-million rates to `CodexModelRates` and
call `EstimateCost` with observed usage and an optional prior cumulative snapshot.
For multiple models use `CodexCostEstimate.Calculate` with a `CodexCostInterval`
for the parent and each child. Use an empty baseline only for a new thread.
Mark child intervals `Disjoint` only when the usage excludes other supplied work.
Inspect `Warnings` for unpriced intervals, overlaps and delayed account snapshots.

## Host functions and discovery

```csharp
var lookup = new CodexFunctionTool("build_label", "Read the build label",
    new System.Text.Json.Nodes.JsonObject { ["type"] = "object" },
    (call, token) => ValueTask.FromResult("preview")) { ReadOnly = true };
var toolsThread = await client.StartThreadAsync(new CodexThreadOptions { Tools = [lookup] });
var servers = await client.ListMcpServerStatusAsync();
```

Functions run with host permissions. Validate arguments, restrict side effects
and observe cancellation. Register callbacks again when resuming a saved thread.
Set `Namespace` to group functions and `DeferLoading` to allow deferred discovery.
Calls are serialized unless `AllowConcurrentReadOnlyTools` and the functions'
`ReadOnly` flags allow sharing. `RunIsolatedAsync` requires the built-in local
launcher, ungrouped functions and explicit instructions. It checks for a fresh
ephemeral thread before running. Isolation limits runtime tools and history.
It provides no operating-system sandbox for callbacks.

Discovery may start MCP servers. The status page projects tool names and
standard capabilities and omits endpoints and diagnostic text.
`UserInputHandler` handles questions with a timeout. `McpElicitationHandler`
handles form or HTTPS prompts separately from approvals. Verify the requesting
server and destination before accepting. `SubAgents` defines named roles using
private local configuration files cleaned up on disposal. Use
`StreamSubAgentEventsAsync` for child activity observed on the parent turn.

`ProcessLauncher` accepts a trusted implementation of `ICodexProcessLauncher`.
The launcher receives arguments and environment, including any credentials.
An explicit `Environment` replaces the inherited environment. With an explicit
`ApiKey`, AppServer initialization verifies ephemeral storage before submitting
the key for login. Bedrock supports API key or access key login with a region.

## Upstream parity scope

The [parity policy](../quality/upstream-parity-gaps.md) describes the maintained
high-level boundary. Generated protocol schemas can contain additional fields.

## Major API Surfaces

- [`CodexClient`](../src/Incursa.OpenAI.Codex/CodexClient.cs): root entry point, async-only, `IAsyncDisposable`, `ObserveEventsAsync()` for the client-wide raw runtime event stream, account login/read/logout methods, `GetAccountRateLimitsAsync()` for account rate-limit windows, and `IsCodexAvailableAsync()` for an executable preflight
- [`CodexThread`](../src/Incursa.OpenAI.Codex/CodexClient.cs): stateful conversation handle
- [`CodexTurn`](../src/Incursa.OpenAI.Codex/CodexClient.cs): single-turn handle with async-enumerable and observable event views
- [`CodexClientOptions`](../src/Incursa.OpenAI.Codex/Options.cs): backend selection, executable path override, API key, configuration, plan-mode defaults, environment, and approval handler
- [`CodexClientOptions.PlanMode`](../src/Incursa.OpenAI.Codex/Options.cs): plan-mode defaults such as `ReasoningEffort`, which serializes to Codex's `plan_mode_reasoning_effort` config key
- [`CodexThreadOptions`](../src/Incursa.OpenAI.Codex/Options.cs): working directory, sandbox, approval, model, reasoning, web search, and thread-scoped settings
- [`CodexTurnOptions`](../src/Incursa.OpenAI.Codex/Options.cs): per-turn model, sandbox, approval, service tier, reasoning, and output schema settings
- [`CodexInputItem`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) and derived types: [`CodexTextInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexImageInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexLocalImageInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexSkillInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), and [`CodexMentionInput`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs)
- [`CodexThreadEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) and [`CodexThreadItem`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) hierarchies for raw streamed runtime data, including [`CodexTurnPlanUpdatedEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), [`CodexPlanDeltaEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs), and [`CodexAccountRateLimitsUpdatedEvent`](../src/Incursa.OpenAI.Codex/ConversationTypes.cs) for pushed plan and rate-limit changes
- [`CodexTurnEvent`](../src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs), [`CodexTurnResult`](../src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs), [`CodexFinalResponseSource`](../src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs), and [`CodexTurnTerminalState`](../src/Incursa.OpenAI.Codex/TurnExecutionTypes.cs) for normalized turn events, explicit final response capture, terminal event tracking, and output diagnostics
- [`CodexRunResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadGoal`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadSnapshot`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountReadResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexAccountRateLimitsResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeCapabilities`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexRuntimeMetadata`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), [`CodexThreadListResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs), and [`CodexModelListResult`](../src/Incursa.OpenAI.Codex/CoreTypes.cs) for result handling and discovery. `CodexRunResult.FinalResponse` stays nullable for commentary-only turns.
- [`CodexException`](../src/Incursa.OpenAI.Codex/Exceptions.cs) and related exception types for runtime, transport, capability, and retry failures

## DI Example

```csharp
using Incursa.OpenAI.Codex;
using Incursa.OpenAI.Codex.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCodex(options =>
{
    options.BackendSelection = CodexBackendSelection.AppServer;
});

var app = builder.Build();

app.MapGet("/hello", async (CodexClient client) =>
{
    CodexThread thread = await client.StartThreadAsync(new CodexThreadOptions
    {
        SkipGitRepoCheck = true,
    });

    CodexRunResult result = await thread.RunAsync("Say hello from Codex in one sentence.");
    return result.FinalResponse;
});

app.Run();
```

Use `AddCodex(IConfiguration)` when you want the client options to bind from configuration instead of an inline callback.

## What To Read Next

- [`docs/sample-modes.md`](sample-modes.md)
- [`samples/Incursa.OpenAI.Codex.Sample/README.md`](../samples/Incursa.OpenAI.Codex.Sample/README.md)
