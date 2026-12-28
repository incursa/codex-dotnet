using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-0032, REQ-CODEX-SDK-0051, REQ-CODEX-SDK-API-0206, REQ-CODEX-SDK-TRANSPORT-0240.

/// <summary>Case-sensitive labels owned by one client. No labels are sent to the runtime.</summary>
public sealed class CodexThreadTags
{
    private readonly OrderedDictionary<string, IReadOnlyList<string>> _tags = new(StringComparer.Ordinal);

    /// <summary>Replaces a thread's labels. Pass no labels to clear them.</summary>
    public void Set(string threadId, params string[] tags)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(tags);
        foreach (string tag in tags)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        }

        lock (_tags)
        {
            if (tags.Length == 0)
            {
                _tags.Remove(threadId);
            }
            else
            {
                _tags[threadId] = Array.AsReadOnly(tags.Distinct(StringComparer.Ordinal).ToArray());
            }
        }
    }

    /// <summary>Returns a snapshot of the labels for an identifier.</summary>
    public IReadOnlyList<string> Get(string threadId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        lock (_tags)
        {
            return _tags.GetValueOrDefault(threadId) ?? [];
        }
    }

    /// <summary>Returns locally tagged identifiers in insertion order, without a server request.</summary>
    public IReadOnlyList<string> Find(string tag)
    {
        lock (_tags)
        {
            return _tags.Where(pair => pair.Value.Contains(tag, StringComparer.Ordinal)).Select(pair => pair.Key).ToArray();
        }
    }

    /// <summary>Returns exact matches in page order.</summary>
    public IReadOnlyList<CodexThreadSummary> Find(string tag, CodexThreadListResult page)
        => page.Threads.Where(thread => Get(thread.Id).Contains(tag, StringComparer.Ordinal)).ToArray();
}

/// <summary>Controls paging through saved turns.</summary>
public sealed record CodexThreadTurnListOptions
{
    /// <summary>Opaque continuation from a previous page.</summary>
    public string? Cursor { get; init; }

    /// <summary>Maximum turns per page.</summary>
    public int? Limit { get; init; }

    /// <summary>Defaults to newest first on the server.</summary>
    public CodexThreadSortDirection? SortDirection { get; init; }
}

/// <summary>Saved turns with full items and opaque pagination tokens.</summary>
public sealed record CodexThreadTurnListResult(
    IReadOnlyList<CodexTurnRecord> Turns,
    string? NextCursor,
    string? BackwardsCursor,
    string? ItemsRevision);

/// <summary>Filters a page of MCP registrations globally or on a running thread.</summary>
public sealed record CodexMcpServerStatusOptions
{
    /// <summary>Restrict discovery to this registration.</summary>
    public string? ServerName { get; init; }

    /// <summary>Only list tools from this connector.</summary>
    public string? ConnectorId { get; init; }

    /// <summary>Select a specific environment for a named server on a thread.</summary>
    public string? EnvironmentId { get; init; }

    /// <summary>Optional thread scope.</summary>
    public string? ThreadId { get; init; }

    /// <summary>Opaque continuation from a previous request with the same scope.</summary>
    public string? Cursor { get; init; }

    /// <summary>Maximum registrations per page.</summary>
    public int? Limit { get; init; }
}

/// <summary>Registration status without endpoint URLs, tool definitions or discovery diagnostics.</summary>
public sealed record CodexMcpServerStatus(
    string Name,
    string? EnvironmentId,
    string AuthStatus,
    string? RuntimeStatus,
    IReadOnlyList<string> Tools,
    IReadOnlyList<string>? Capabilities,
    bool? ToolDiscoveryFailed)
{
    /// <inheritdoc/>
    public override string ToString() => nameof(CodexMcpServerStatus);
}

/// <summary>One page of MCP registrations.</summary>
public sealed record CodexMcpServerStatusPage(IReadOnlyList<CodexMcpServerStatus> Servers, string? NextCursor)
{
    /// <inheritdoc/>
    public override string ToString() => $"{nameof(CodexMcpServerStatusPage)} ({Servers.Count})";
}

public sealed partial class CodexClient
{
    /// <summary>Gets the labels for this client instance.</summary>
    public CodexThreadTags ThreadTags { get; } = new();

    /// <summary>Permanently deletes a saved thread and its descendants. Requires explicit confirmation.</summary>
    public async Task DeleteThreadAsync(string threadId, bool confirm, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        if (!confirm)
        {
            throw new ArgumentException("Permanent deletion requires confirmation.", nameof(confirm));
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await AppServer(nameof(DeleteThreadAsync)).DeleteThreadAsync(threadId, cancellationToken).ConfigureAwait(false);
        ThreadTags.Set(threadId);
    }

    /// <summary>Updates the read position only if the supplied revision is current.</summary>
    public async Task<CodexThreadReadState> UpdateThreadReadStateAsync(
        string threadId, bool read, string expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRevision);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await AppServer(nameof(UpdateThreadReadStateAsync)).UpdateReadStateAsync(threadId, read, expectedRevision, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a page of full turns without resuming the saved conversation.</summary>
    public async Task<CodexThreadTurnListResult> ListThreadTurnsAsync(
        string threadId,
        CodexThreadTurnListOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await AppServer(nameof(ListThreadTurnsAsync)).ListThreadTurnsAsync(threadId, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Discovers MCP registrations. Discovery can start servers without invoking a tool.</summary>
    public async Task<CodexMcpServerStatusPage> ListMcpServerStatusAsync(
        CodexMcpServerStatusOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await AppServer(nameof(ListMcpServerStatusAsync)).ListMcpServerStatusAsync(options, cancellationToken).ConfigureAwait(false);
    }

    internal CodexAppServerTransport AppServer(string operation)
    {
        ThrowIfDisposed();
        return _transport as CodexAppServerTransport ?? throw new CodexCapabilityNotSupportedException(operation, Options.BackendSelection);
    }
}

public sealed partial class CodexThread
{
    private readonly List<CodexTextInput> _queued = [];
    private bool _resumeOnTurn;

    /// <summary>Prepends trusted user text to the next turn on this handle, once.</summary>
    public Task QueueContextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        lock (_queued)
        {
            _queued.Add(new CodexTextInput { Text = text });
        }

        return Task.CompletedTask;
    }

    /// <summary>Appends standalone tool output to an idle thread without starting a turn.</summary>
    public async Task AddContextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        CodexAppServerTransport server = _client.AppServer(nameof(AddContextAsync));
        string id = await EnsureThreadIdAsync(cancellationToken).ConfigureAwait(false);
        await server.AddContextAsync(id, text, cancellationToken).ConfigureAwait(false);
    }

    private async Task ResumeIfNeededAsync(CancellationToken cancellationToken)
    {
        await _idGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_resumeOnTurn)
            {
                await _client.ResumeThreadHandleAsync(_id!, _defaults, cancellationToken).ConfigureAwait(false);
                _resumeOnTurn = false;
            }
        }
        finally
        {
            _idGate.Release();
        }
    }
}

public sealed partial class CodexTurn
{
    /// <summary>Requests a model for later steps of this turn. Returns false if the target is no longer active.</summary>
    public async Task<bool> SetModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return await UpdateSettingsAsync(new CodexTurnSettings { Model = model }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes active turn settings. Returns false when the target is unavailable.</summary>
    public async Task<bool> UpdateSettingsAsync(CodexTurnSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return await Client.AppServer(nameof(UpdateSettingsAsync)).UpdateSettingsAsync(ThreadId, Id, settings, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed partial class CodexAppServerTransport
{
    private readonly HashSet<string> _injecting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _starting = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeGoals = new(StringComparer.Ordinal);

    internal async Task<CodexThreadReadState> UpdateReadStateAsync(
        string threadId, bool read, string expectedRevision, CancellationToken cancellationToken)
    {
        JsonObject response = await RequestObjectAsync("thread/readState/update", new JsonObject
        {
            ["threadId"] = threadId,
            ["operation"] = new JsonObject { ["type"] = read ? "read" : "unread" },
            ["expectedRevision"] = expectedRevision,
        }, cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseReadState(GetRequiredObject(response, "readState"));
    }

    internal async Task DeleteThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        await RequestObjectAsync("thread/delete", new JsonObject { ["threadId"] = threadId }, cancellationToken).ConfigureAwait(false);
        _tools.TryRemove(threadId, out _);
    }

    internal async Task<bool> UpdateSettingsAsync(string threadId, string turnId, CodexTurnSettings settings, CancellationToken cancellationToken)
    {
        JsonObject result = await RequestObjectAsync("turn/settings/update",
            CodexProtocol.BuildTurnSettingsParams(threadId, turnId, settings), cancellationToken).ConfigureAwait(false);
        return GetString(result, "status") switch
        {
            "applied" => true,
            "targetUnavailable" => false,
            _ => throw new CodexInvalidRequestException("Unexpected turn settings response."),
        };
    }

    internal async Task AddContextAsync(string threadId, string text, CancellationToken cancellationToken)
    {
        lock (_sessionGate)
        {
            if (_starting.ContainsKey(threadId) || _sessionsByThreadId.ContainsKey(threadId)
                || _activeGoals.Contains(threadId) || !_injecting.Add(threadId))
            {
                throw new CodexInvalidRequestException("Adding context requires an idle thread.");
            }
        }

        try
        {
            CodexThreadSnapshot snapshot = await ReadThreadAsync(threadId, null, cancellationToken).ConfigureAwait(false);
            if (snapshot.Status is not CodexIdleThreadStatus)
            {
                throw new CodexInvalidRequestException("Adding context requires an idle thread.");
            }

            await RequestObjectAsync("thread/inject_items", new JsonObject
            {
                ["threadId"] = threadId,
                ["items"] = new JsonArray(new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["name"] = "add_context",
                    ["output"] = text,
                }),
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sessionGate)
            {
                _injecting.Remove(threadId);
            }
        }
    }

    internal async Task<CodexThreadTurnListResult> ListThreadTurnsAsync(
        string threadId, CodexThreadTurnListOptions? options, CancellationToken cancellationToken)
    {
        JsonObject request = new() { ["threadId"] = threadId, ["itemsView"] = "full" };
        if (options?.Cursor is not null)
        {
            request["cursor"] = options.Cursor;
        }

        if (options?.Limit is { } limit)
        {
            request["limit"] = limit;
        }

        if (options?.SortDirection is { } sort)
        {
            request["sortDirection"] = sort == CodexThreadSortDirection.Asc ? "asc" : "desc";
        }

        JsonObject response = await RequestObjectAsync("thread/turns/list", request, cancellationToken).ConfigureAwait(false);
        if (response["data"] is not JsonArray data || data.Any(item => item is not JsonObject turn || GetString(turn, "itemsView") != "full"))
        {
            throw new CodexInvalidRequestException("Incomplete saved turn page.");
        }

        return new CodexThreadTurnListResult(
            data.Select(item => CodexProtocol.ParseTurnRecord(item!.AsObject())).ToArray(),
            GetString(response, "nextCursor"), GetString(response, "backwardsCursor"), GetString(response, "itemsRevision"));
    }

    internal async Task<CodexMcpServerStatusPage> ListMcpServerStatusAsync(
        CodexMcpServerStatusOptions? options, CancellationToken cancellationToken)
    {
        if (options?.EnvironmentId is not null &&
            (string.IsNullOrWhiteSpace(options.ThreadId) || string.IsNullOrWhiteSpace(options.ServerName)))
        {
            throw new ArgumentException("Environment selection requires both a server and a thread.", nameof(options));
        }

        JsonObject request = new() { ["detail"] = "toolsAndAuthOnly" };
        if (options?.EnvironmentId is not null)
        {
            request["environmentId"] = options.EnvironmentId;
        }

        if (options?.ServerName is not null)
        {
            request["serverName"] = options.ServerName;
        }

        if (options?.ConnectorId is not null)
        {
            request["connectorId"] = options.ConnectorId;
        }

        if (options?.ThreadId is not null)
        {
            request["threadId"] = options.ThreadId;
        }

        if (options?.Cursor is not null)
        {
            request["cursor"] = options.Cursor;
        }

        if (options?.Limit is { } limit)
        {
            request["limit"] = limit;
        }

        try
        {
            JsonObject page = await RequestObjectAsync("mcpServerStatus/list", request, cancellationToken).ConfigureAwait(false);
            string[] standard = ["completions", "logging", "prompts", "resources", "tasks", "tools"];
            List<CodexMcpServerStatus> servers = [];
            foreach (JsonNode? node in page["data"]!.AsArray())
            {
                JsonObject server = node!.AsObject();
                servers.Add(new CodexMcpServerStatus(
                    server["name"]!.GetValue<string>(), GetString(server, "environmentId"),
                    server["authStatus"]!.GetValue<string>(), GetString(server, "runtimeStatus"),
                    server["tools"]!.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(),
                    server["serverCapabilities"] is JsonObject capabilities ? standard.Where(capabilities.ContainsKey).ToArray() : null,
                    server.ContainsKey("toolsError") ? server["toolsError"] is not null : null));
            }

            return new CodexMcpServerStatusPage(servers, GetString(page, "nextCursor"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Diagnostics and discovery errors may contain credentials.
            throw new CodexInvalidRequestException("MCP server status request failed.");
        }
    }
}

/// <summary>Saved read position. A null position means read.</summary>
public sealed record CodexThreadReadState(string Revision, string? FirstUnreadPosition, string? FirstUnreadTurnId);
