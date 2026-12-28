using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-API-0202, REQ-CODEX-SDK-API-0205, REQ-CODEX-SDK-STRUCTURE-0282, REQ-CODEX-SDK-CATALOG-0305, REQ-CODEX-SDK-HELPERS-0319, REQ-CODEX-SDK-CATALOG-0311, REQ-CODEX-SDK-CATALOG-0312.

/// <summary>
/// Handles a runtime approval request and returns the approval response payload.
/// </summary>
/// <param name="action">The approval action requested by the Codex runtime.</param>
/// <param name="request">The raw approval request payload, when one was supplied.</param>
/// <returns>The response payload to send back to the runtime, or <see langword="null"/> for no payload.</returns>
public delegate JsonObject? CodexApprovalHandler(string action, JsonObject? request);

/// <summary>
/// Represents the decision returned for a runtime approval request.
/// </summary>
public enum CodexApprovalDecision
{
    /// <summary>Declines the requested operation.</summary>
    Decline,

    /// <summary>Approves the requested operation.</summary>
    Accept,

    /// <summary>Approves the requested operation for the current session.</summary>
    AcceptForSession,

    /// <summary>Cancels the requested operation.</summary>
    Cancel,
}

/// <summary>
/// Describes a server-initiated approval request from the Codex runtime.
/// </summary>
/// <param name="RequestId">The JSON-RPC request identifier.</param>
/// <param name="Method">The JSON-RPC method name.</param>
/// <param name="Parameters">The raw request parameters, when supplied.</param>
public sealed record CodexApprovalRequest(string RequestId, string Method, JsonObject? Parameters);

/// <summary>
/// Handles a runtime approval request asynchronously.
/// </summary>
/// <param name="request">The approval request, including its JSON-RPC identity and parameters.</param>
/// <param name="cancellationToken">A token that is canceled when the Codex transport shuts down.</param>
/// <returns>The typed decision to send back to the runtime.</returns>
public delegate ValueTask<CodexApprovalDecision> CodexAsyncApprovalHandler(
    CodexApprovalRequest request,
    CancellationToken cancellationToken);

/// <summary>
/// Represents a value that can be serialized into Codex configuration.
/// </summary>
public abstract record CodexConfigValue;

/// <summary>
/// Represents a string value in Codex configuration.
/// </summary>
/// <param name="Value">The string configuration value.</param>
public sealed record CodexConfigStringValue(string Value) : CodexConfigValue;

/// <summary>
/// Represents a numeric value in Codex configuration.
/// </summary>
/// <param name="Value">The numeric configuration value.</param>
public sealed record CodexConfigNumberValue(double Value) : CodexConfigValue;

/// <summary>
/// Represents a Boolean value in Codex configuration.
/// </summary>
/// <param name="Value">The Boolean configuration value.</param>
public sealed record CodexConfigBooleanValue(bool Value) : CodexConfigValue;

/// <summary>
/// Represents an array value in Codex configuration.
/// </summary>
public sealed record CodexConfigArrayValue : CodexConfigValue
{
    /// <summary>
    /// Gets the ordered configuration values in the array.
    /// </summary>
    public IReadOnlyList<CodexConfigValue> Items { get; init; } = [];
}

/// <summary>
/// Represents an object value in Codex configuration.
/// </summary>
public sealed record CodexConfigObject : CodexConfigValue
{
    /// <summary>
    /// Gets the object properties keyed by configuration name.
    /// </summary>
    public IReadOnlyDictionary<string, CodexConfigValue> Values { get; init; } =
        new Dictionary<string, CodexConfigValue>(StringComparer.Ordinal);
}

/// <summary>
/// Configures defaults used when creating or resuming a Codex thread.
/// </summary>
public record CodexThreadOptions
{
    internal bool IsolatedDynamicTools { get; init; }

    /// <summary>Local functions to register on start or bind on resume or fork.</summary>
    public IReadOnlyList<CodexFunctionTool>? Tools { get; init; }

    /// <summary>
    /// Gets the approval policy applied to turns in the thread.
    /// </summary>
    public CodexApprovalPolicy? ApprovalPolicy { get; init; }

    /// <summary>
    /// Gets the reviewer used for approval prompts.
    /// </summary>
    public CodexApprovalsReviewer? ApprovalsReviewer { get; init; }

    /// <summary>
    /// Gets base instructions that seed the thread.
    /// </summary>
    public string? BaseInstructions { get; init; }

    /// <summary>
    /// Gets additional runtime configuration to pass to Codex.
    /// </summary>
    public CodexConfigObject? Config { get; init; }

    /// <summary>
    /// Gets developer instructions that guide the thread.
    /// </summary>
    public string? DeveloperInstructions { get; init; }

    /// <summary>
    /// Gets a value indicating whether the thread should be ephemeral.
    /// </summary>
    public bool? Ephemeral { get; init; }

    /// <summary>
    /// Gets the model identifier to use for the thread.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    /// Gets the model provider identifier to use for the thread.
    /// </summary>
    public string? ModelProvider { get; init; }

    /// <summary>
    /// Gets the personality setting applied to the thread.
    /// </summary>
    public CodexPersonality? Personality { get; init; }

    /// <summary>
    /// Gets the sandbox policy applied to the thread.
    /// </summary>
    public CodexSandboxPolicy? Sandbox { get; init; }

    /// <summary>
    /// Gets the service tier requested for the thread.
    /// </summary>
    public CodexServiceTier? ServiceTier
    {
        get;
        init
        {
            field = value;
            HasServiceTier = true;
        }
    }

    internal bool HasServiceTier { get; private init; }

    /// <summary>
    /// Gets the working directory used by the thread.
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Gets the service name reported to the Codex runtime.
    /// </summary>
    public string? ServiceName { get; init; }

    /// <summary>
    /// Gets the source that started the current thread session.
    /// </summary>
    public CodexThreadStartSource? SessionStartSource { get; init; }

    /// <summary>
    /// Gets the origin classification associated with the thread.
    /// </summary>
    public CodexThreadSource? ThreadSource { get; init; }

    /// <summary>
    /// Gets the default reasoning effort used for thread turns.
    /// </summary>
    public CodexReasoningEffort? ModelReasoningEffort { get; init; }

    /// <summary>
    /// Gets a value indicating whether network access should be enabled.
    /// </summary>
    public bool? NetworkAccessEnabled { get; init; }

    /// <summary>
    /// Gets the web-search mode requested for the thread.
    /// </summary>
    public CodexWebSearchMode? WebSearchMode { get; init; }

    /// <summary>
    /// Gets a value indicating whether web search should be enabled.
    /// </summary>
    public bool? WebSearchEnabled { get; init; }

    /// <summary>
    /// Gets a value indicating whether the runtime should skip the Git repository check.
    /// </summary>
    public bool? SkipGitRepoCheck { get; init; }

    /// <summary>
    /// Gets additional directories made available to the thread.
    /// </summary>
    public IReadOnlyList<string>? AdditionalDirectories { get; init; }

    /// <summary>Gets a value indicating whether resumed or forked threads should include their turn history.</summary>
    public bool? IncludeTurns { get; init; }
}

/// <summary>
/// Configures a request to fork an existing Codex thread.
/// </summary>
public sealed record CodexThreadForkOptions : CodexThreadOptions;

/// <summary>
/// Configures an individual Codex turn.
/// </summary>
public sealed record CodexTurnOptions
{
    /// <summary>Replaces context by source. An empty map clears it.</summary>
    public IReadOnlyDictionary<string, CodexAdditionalContext>? AdditionalContext { get; init; }

    /// <summary>Replaces unprotected client metadata.</summary>
    public IReadOnlyDictionary<string, string>? ClientMetadata { get; init; }

    /// <summary>Merges turn metadata after replacement.</summary>
    public IReadOnlyDictionary<string, string>? ClientMetadataPatch { get; init; }

    /// <summary>Turn that triggered this work.</summary>
    public string? ParentTurnId { get; init; }

    /// <summary>First turn in the chain of work.</summary>
    public string? RootTurnId { get; init; }

    /// <summary>Caller-supplied message identifier.</summary>
    public string? ClientUserMessageId { get; init; }

    /// <summary>Plugins to disable for this turn.</summary>
    public IReadOnlyList<string>? DisabledPluginIds { get; init; }

    /// <summary>
    /// Gets the approval policy applied to this turn.
    /// </summary>
    public CodexApprovalPolicy? ApprovalPolicy { get; init; }

    /// <summary>
    /// Gets the reviewer used for approval prompts during this turn.
    /// </summary>
    public CodexApprovalsReviewer? ApprovalsReviewer { get; init; }

    /// <summary>
    /// Gets the reasoning effort requested for this turn.
    /// </summary>
    public CodexReasoningEffort? Effort { get; init; }

    /// <summary>
    /// Gets the model identifier used for this turn.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    /// Gets the structured output schema requested for this turn.
    /// </summary>
    public JsonNode? OutputSchema { get; init; }

    /// <summary>
    /// Gets the personality setting applied to this turn.
    /// </summary>
    public CodexPersonality? Personality { get; init; }

    /// <summary>
    /// Gets the sandbox policy applied to this turn.
    /// </summary>
    public CodexSandboxPolicy? SandboxPolicy { get; init; }

    /// <summary>
    /// Gets the service tier requested for this turn.
    /// </summary>
    public CodexServiceTier? ServiceTier
    {
        get;
        init
        {
            field = value;
            HasServiceTier = true;
        }
    }

    internal bool HasServiceTier { get; private init; }

    /// <summary>
    /// Gets the service tier used only for this new turn request. A null value inherits
    /// the thread tier; <see cref="CodexServiceTier.Default"/> explicitly requests the standard tier.
    /// </summary>
    public CodexServiceTier? ServiceTierForTurn { get; init; }

    /// <summary>
    /// Gets the reasoning-summary setting requested for this turn.
    /// </summary>
    public CodexReasoningSummary? Summary { get; init; }

    /// <summary>
    /// Gets the working directory used by this turn.
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Gets the source that initiated this turn, for attribution in thread history.</summary>
    public string? Source { get; init; }

    /// <summary>
    /// Gets the source classification for the caller that starts this turn.
    /// The runtime ignores this value when the request steers an already active turn.
    /// </summary>
    public string? TurnTrigger { get; init; }

    /// <summary>Gets the experimental cyber-access program for this turn.</summary>
    public CodexCyberAccessProgram? CyberAccessProgram { get; init; }
}

/// <summary>
/// Configures a request to attach to an already-running Codex turn.
/// </summary>
public sealed record CodexTurnAttachOptions
{
    /// <summary>
    /// Gets thread resume options used while re-subscribing to the active thread.
    /// </summary>
    public CodexThreadOptions? ResumeOptions { get; init; }
}

/// <summary>
/// Configures a request to read a Codex thread snapshot.
/// </summary>
public sealed record CodexThreadReadOptions
{
    /// <summary>
    /// Gets a value indicating whether turn records should be included.
    /// </summary>
    public bool IncludeTurns { get; init; }
}

/// <summary>
/// Configures a request to list Codex threads.
/// </summary>
public sealed record CodexThreadListOptions
{
    /// <summary>Restricts history to the signed-in account.</summary>
    public bool? CurrentAccountOnly { get; init; }

    /// <summary>Limits the page to these thread identifiers.</summary>
    public IReadOnlyList<string>? IncludedThreadIds { get; init; }

    /// <summary>Omits these thread identifiers.</summary>
    public IReadOnlyList<string>? ExcludedThreadIds { get; init; }

    /// <summary>Filters by client originator.</summary>
    public IReadOnlyList<string>? Originators { get; init; }

    /// <summary>
    /// Gets an archive filter for listed threads.
    /// </summary>
    public bool? Archived { get; init; }

    /// <summary>
    /// Gets the pagination cursor returned by a previous list request.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>
    /// Gets the working-directory filter for listed threads.
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Gets the working-directory filters for listed threads.
    /// </summary>
    public IReadOnlyList<string>? WorkingDirectories { get; init; }

    /// <summary>
    /// Gets the maximum number of threads to return.
    /// </summary>
    public int? Limit { get; init; }

    /// <summary>
    /// Gets the model-provider filters for listed threads.
    /// </summary>
    public IReadOnlyList<string>? ModelProviders { get; init; }

    /// <summary>
    /// Gets the search text used to filter listed threads.
    /// </summary>
    public string? SearchTerm { get; init; }

    /// <summary>
    /// Gets the sort key used for listed threads.
    /// </summary>
    public CodexThreadSortKey? SortKey { get; init; }

    /// <summary>
    /// Gets the sort direction used for listed threads.
    /// </summary>
    public CodexThreadSortDirection? SortDirection { get; init; }

    /// <summary>
    /// Gets the source-kind filters for listed threads.
    /// </summary>
    public IReadOnlyList<CodexThreadSourceKind>? SourceKinds { get; init; }

    /// <summary>
    /// Gets a value indicating whether the state database should be queried only.
    /// </summary>
    public bool? UseStateDbOnly { get; init; }

    /// <summary>
    /// Gets the optional section filter for listed threads.
    /// </summary>
    public string? SectionId
    {
        get;
        init
        {
            field = value;
            HasSectionId = true;
        }
    }

    internal bool HasSectionId { get; private init; }
}

/// <summary>
/// Configures a request to list available Codex models.
/// </summary>
public sealed record CodexModelListOptions
{
    /// <summary>Selects a configured provider.</summary>
    public string? ModelProvider { get; init; }

    /// <summary>Opaque continuation from the previous page.</summary>
    public string? Cursor { get; init; }

    /// <summary>Maximum number of models to return.</summary>
    public int? Limit { get; init; }

    /// <summary>
    /// Gets a value indicating whether hidden models should be returned.
    /// </summary>
    public bool IncludeHidden { get; init; }
}

/// <summary>
/// Configures plan-mode-specific defaults for the Codex runtime.
/// </summary>
public sealed record CodexPlanModeOptions
{
    /// <summary>
    /// Gets or sets the reasoning effort to use when Plan mode is active.
    /// </summary>
    public CodexReasoningEffort? ReasoningEffort { get; init; }
}

/// <summary>
/// Configures the Codex client and the transport it uses to communicate with the runtime.
/// </summary>
public sealed class CodexClientOptions
{
    /// <summary>Named roles for the local app-server process.</summary>
    public IReadOnlyDictionary<string, CodexSubAgentDefinition>? SubAgents { get; set; }

    /// <summary>Answers questions on the local app-server connection.</summary>
    public CodexUserInputHandler? UserInputHandler { get; set; }

    /// <summary>Maximum time to wait for a question response.</summary>
    public TimeSpan UserInputTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Handles standard MCP prompts. Unhandled prompts are canceled.</summary>
    public CodexMcpElicitationHandler? McpElicitationHandler { get; set; }

    /// <summary>Allows concurrent read-only functions. All other calls remain exclusive.</summary>
    public bool AllowConcurrentReadOnlyTools { get; set; }

    /// <summary>
    /// Gets or sets the backend transport selected for the client.
    /// </summary>
    public CodexBackendSelection BackendSelection { get; set; } = CodexBackendSelection.AppServer;

    /// <summary>
    /// Gets or sets an explicit path to the Codex executable.
    /// </summary>
    public string? CodexPathOverride { get; set; }

    /// <summary>
    /// Gets or sets the base URL used by the app-server backend.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Gets or sets the API key supplied to the selected backend.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Gets or sets additional runtime configuration.
    /// </summary>
    public CodexConfigObject? Config { get; set; }

    /// <summary>
    /// Gets or sets raw <c>--config key=value</c> overrides passed unchanged to the Codex CLI.
    /// Values are emitted as repeated <c>--config</c> arguments after structured configuration
    /// and before SDK-managed overrides.
    /// </summary>
    public IReadOnlyList<string>? RawConfigOverrides { get; set; }

    /// <summary>
    /// Gets or sets plan-mode-specific defaults.
    /// </summary>
    public CodexPlanModeOptions? PlanMode { get; set; }

    /// <summary>
    /// Gets or sets environment variables passed to spawned Codex processes.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>
    /// Gets or sets the machine-readable client name reported to the runtime.
    /// </summary>
    public string? ClientName { get; set; }

    /// <summary>
    /// Gets or sets the human-readable client title reported to the runtime.
    /// </summary>
    public string? ClientTitle { get; set; }

    /// <summary>
    /// Gets or sets the client version reported to the runtime.
    /// </summary>
    public string? ClientVersion { get; set; }

    /// <summary>Gets or sets whether requests requiring Codex 0.151.0 features fail when the runtime version is unknown or too old.</summary>
    public bool RequireCompatibleRuntime { get; set; }

    /// <summary>
    /// Gets or sets the callback used to handle runtime approval requests.
    /// </summary>
    public CodexApprovalHandler? ApprovalHandler { get; set; }

    /// <summary>
    /// Gets or sets the asynchronous, typed callback used to handle runtime approval requests.
    /// When set, <see cref="ApprovalHandler"/> must be <see langword="null"/>.
    /// </summary>
    public CodexAsyncApprovalHandler? AsyncApprovalHandler { get; set; }

    /// <summary>Optional trusted local launcher. It receives the effective process environment.</summary>
    public ICodexProcessLauncher? ProcessLauncher { get; set; }
}

/// <summary>Source-labelled context. Untrusted content is represented as tool output.</summary>
public sealed record CodexAdditionalContext(string Value, string? Name = null)
{
    /// <summary>Set only for trusted instructions authored by the host application.</summary>
    public bool Application { get; init; }
}

/// <summary>Structured steering input with its own attribution and context.</summary>
public sealed record CodexSteerRequest(IReadOnlyList<CodexInputItem> Input)
{
    /// <summary>Caller-supplied identifier for the steering message.</summary>
    public string? ClientUserMessageId { get; init; }

    /// <summary>Replaces unprotected client metadata.</summary>
    public IReadOnlyDictionary<string, string>? ClientMetadata { get; init; }

    /// <summary>Merges metadata after replacement.</summary>
    public IReadOnlyDictionary<string, string>? ClientMetadataPatch { get; init; }

    /// <summary>Replaces context by source. An empty map clears it.</summary>
    public IReadOnlyDictionary<string, CodexAdditionalContext>? AdditionalContext { get; init; }
}

/// <summary>Settings for later steps of an active turn. Future turns keep their defaults.</summary>
public sealed record CodexTurnSettings
{
    /// <summary>Model to use after publication.</summary>
    public string? Model { get; init; }

    /// <summary>Reasoning effort for later steps.</summary>
    public CodexReasoningEffort? Effort { get; init; }

    /// <summary>Summary preference for later steps.</summary>
    public CodexReasoningSummary? Summary { get; init; }

    /// <summary>Reviewer for subsequent approvals.</summary>
    public CodexApprovalsReviewer? ApprovalsReviewer { get; init; }

    /// <summary>Requested speed. Explicit null clears it and omission preserves it.</summary>
    public CodexServiceTier? ServiceTier
    {
        get;
        init
        {
            field = value;
            HasServiceTier = true;
        }
    }

    internal bool HasServiceTier { get; private init; }
}
