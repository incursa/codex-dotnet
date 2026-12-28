using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-0021, REQ-CODEX-SDK-API-0205, REQ-CODEX-SDK-TRANSPORT-0243.

/// <summary>A host function invocation. Validate arguments before performing work.</summary>
public sealed record CodexToolCall(string ThreadId, string TurnId, string CallId, JsonObject Arguments);

/// <summary>Declares a thread-scoped function and its local implementation.</summary>
public sealed record CodexFunctionTool(
    string Name,
    string Description,
    JsonObject InputSchema,
    Func<CodexToolCall, CancellationToken, ValueTask<string>> Execute)
{
    /// <summary>Optional output schema for structured tool results.</summary>
    public JsonObject? OutputSchema { get; init; }

    /// <summary>Groups related tools under a common name.</summary>
    public string? Namespace { get; init; }

    /// <summary>Shared description for this namespace.</summary>
    public string? NamespaceDescription { get; init; }

    /// <summary>Allows discovery of a namespaced function on demand.</summary>
    public bool DeferLoading { get; init; }

    /// <summary>Allows concurrent calls with other read-only functions when enabled on the client.</summary>
    public bool ReadOnly { get; init; }
}

/// <summary>One runtime question with optional choices.</summary>
public sealed record CodexQuestion(string Id, string Header, string Question, bool IsOther, bool IsSecret, IReadOnlyList<string> Options);

/// <summary>Questions submitted together for a turn.</summary>
public sealed record CodexUserInputRequest(string ThreadId, string TurnId, string ItemId, IReadOnlyList<CodexQuestion> Questions);

/// <summary>Returns one answer per question identifier, or null to decline.</summary>
public delegate ValueTask<IReadOnlyDictionary<string, string>?> CodexUserInputHandler(
    CodexUserInputRequest request, CancellationToken cancellationToken);

/// <summary>A standard MCP form or HTTPS URL prompt.</summary>
public sealed record CodexMcpElicitationRequest(
    string ThreadId, string TurnId, string ServerName, string Message, JsonObject? RequestedSchema, Uri? Url,
    string? EnvironmentId, string? ElicitationId);

/// <summary>Returns accept, decline or cancel with optional form answers.</summary>
public sealed record CodexMcpElicitationResponse(string Action, JsonObject? Content = null);

/// <summary>Answers a standard MCP prompt.</summary>
public delegate ValueTask<CodexMcpElicitationResponse> CodexMcpElicitationHandler(
    CodexMcpElicitationRequest request, CancellationToken cancellationToken);

public sealed partial class CodexClient
{
    /// <summary>Runs one text turn in a fresh ephemeral process with only the supplied functions.</summary>
    public async Task<CodexRunResult> RunIsolatedAsync(
        string input, IReadOnlyList<CodexFunctionTool> tools, string baseInstructions, string developerInstructions,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseInstructions);
        ArgumentException.ThrowIfNullOrWhiteSpace(developerInstructions);
        ArgumentNullException.ThrowIfNull(tools);
        EnsureCapability(Options.BackendSelection == CodexBackendSelection.AppServer, nameof(RunIsolatedAsync));
        CodexFunctionTool[] functions = tools.ToArray();
        if (functions.Length == 0 || functions.Any(tool => tool.Namespace is not null || tool.DeferLoading)
            || Options.RawConfigOverrides is { Count: > 0 } || Options.Config is not null || Options.SubAgents is { Count: > 0 })
        {
            throw new ArgumentException("Isolated jobs require ungrouped functions and no configuration overrides.");
        }

        if (Options.ProcessLauncher is not ProcessCodexProcessLauncher)
        {
            throw new NotSupportedException("Isolated jobs require the built-in local launcher.");
        }

        await using CodexClient isolated = new(new CodexClientOptions
        {
            CodexPathOverride = Options.CodexPathOverride,
            Environment = Options.Environment,
            ApiKey = Options.ApiKey,
            BaseUrl = Options.BaseUrl,
            AllowConcurrentReadOnlyTools = Options.AllowConcurrentReadOnlyTools,
        });
        CodexThread thread = await isolated.StartThreadAsync(new CodexThreadOptions
        {
            Tools = functions,
            IsolatedDynamicTools = true,
            Ephemeral = true,
            BaseInstructions = baseInstructions,
            DeveloperInstructions = developerInstructions,
        }, cancellationToken).ConfigureAwait(false);
        return await thread.RunAsync(input, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}

internal sealed partial class CodexAppServerTransport
{
    private readonly ConcurrentDictionary<string, CodexFunctionTool[]> _tools = new(StringComparer.Ordinal);
    private readonly CodexToolQueue _toolQueue = new();

    private async Task<CodexThreadHandleState> OpenThreadAsync(
        string method, JsonObject request, CodexThreadOptions? options, CancellationToken cancellationToken)
    {
        CodexFunctionTool[] tools = options?.Tools?.ToArray() ?? [];
        if (_options.UserInputHandler is not null)
        {
            JsonObject config = request["config"]?.AsObject() ?? new JsonObject();
            const string feature = "default_mode_request_user_input";
            if (config["features." + feature]?.GetValue<bool>() == false ||
                config["features"]?[feature]?.GetValue<bool>() == false)
            {
                throw new ArgumentException("The user input feature is disabled.", nameof(options));
            }

            if (config["features"] is JsonObject features)
            {
                features[feature] = true;
            }
            else
            {
                config["features." + feature] = true;
            }

            request["config"] = config;
        }

        if (tools.Length > 0)
        {
            JsonArray definitions = BuildToolDefinitions(tools);
            if (method == "thread/start")
            {
                request["dynamicTools"] = definitions;
            }

            if (method == "thread/resume")
            {
                request["dynamicToolRegistrations"] = new JsonArray(tools.Select(tool =>
                    new JsonObject { ["name"] = tool.Name, ["namespace"] = tool.Namespace }).ToArray());
            }
        }

        if (options?.IsolatedDynamicTools == true)
        {
            request["isolatedDynamicTools"] = true;
            request["environments"] = new JsonArray();
        }

        void Bind(JsonNode? response)
        {
            JsonObject thread = response?["thread"]?.AsObject() ?? throw new CodexInvalidRequestException("Missing tool thread.");
            string? id = GetString(thread, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new CodexInvalidRequestException("Missing tool thread identifier.");
            }

            if (options?.IsolatedDynamicTools == true)
            {
                ValidateIsolation(response!.AsObject(), thread);
            }

            _tools[id] = tools;
        }

        // A resumed thread can replay an outstanding call immediately after the response.
        JsonObject payload = await RequestObjectAsync(method, request, cancellationToken, options?.Tools is null ? null : Bind).ConfigureAwait(false);
        return CodexProtocol.ParseThreadHandleState(payload, options);
    }

    internal static void ValidateIsolation(JsonObject response, JsonObject thread)
    {
        if (response["isolatedDynamicTools"]?.GetValue<bool>() != true || response["instructionSources"] is not JsonArray { Count: 0 }
                || thread["ephemeral"]?.GetValue<bool>() != true || thread["environments"] is not JsonArray { Count: 0 }
                || thread["turns"] is not JsonArray { Count: 0 } || thread["status"]?["type"]?.GetValue<string>() != "idle"
                || thread["path"] is not null || thread["forkedFromId"] is not null || thread["parentThreadId"] is not null)
        {
            throw new CodexInvalidRequestException("The server did not confirm a fresh isolated thread.");
        }
    }

    internal static JsonArray BuildToolDefinitions(IEnumerable<CodexFunctionTool> tools)
    {
        JsonArray definitions = [];
        Dictionary<string, JsonObject> groups = new(StringComparer.Ordinal);
        HashSet<(string?, string)> names = [];
        foreach (CodexFunctionTool tool in tools)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tool.Name);
            ArgumentNullException.ThrowIfNull(tool.Execute);
            ArgumentNullException.ThrowIfNull(tool.InputSchema);
            if (tool.Name is "exec_command" or "shell_command" || !names.Add((tool.Namespace, tool.Name))
                || ((tool.DeferLoading || tool.Namespace is not null) && string.IsNullOrWhiteSpace(tool.Namespace)))
            {
                throw new ArgumentException("Invalid, reserved or duplicate function name.", nameof(tools));
            }

            JsonObject definition = new()
            {
                ["type"] = "function",
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            };
            if (tool.OutputSchema is not null)
            {
                definition["outputSchema"] = tool.OutputSchema.DeepClone();
            }

            if (tool.DeferLoading)
            {
                definition["deferLoading"] = true;
            }

            if (tool.Namespace is not { } scope)
            {
                definitions.Add(definition);
                continue;
            }

            string description = tool.NamespaceDescription ?? string.Empty;
            if (!groups.TryGetValue(scope, out JsonObject? group))
            {
                group = new JsonObject { ["type"] = "namespace", ["name"] = scope, ["description"] = description, ["tools"] = new JsonArray() };
                groups.Add(scope, group);
                definitions.Add(group);
            }
            else if (GetString(group, "description") != description)
            {
                throw new ArgumentException("Namespace descriptions must agree.", nameof(tools));
            }

            group["tools"]!.AsArray().Add(definition);
        }

        return definitions;
    }

    private async ValueTask<JsonObject> HandleToolRequestAsync(string method, JsonObject? request, CancellationToken token)
    {
        try
        {
            string? threadId = GetString(request, "threadId");
            string? turnId = GetString(request, "turnId");
            if (request is not null && !string.IsNullOrWhiteSpace(threadId) && !string.IsNullOrWhiteSpace(turnId))
            {
                if (method == "item/tool/call" && _tools.TryGetValue(threadId, out CodexFunctionTool[]? tools))
                {
                    CodexFunctionTool? tool = tools.FirstOrDefault(candidate =>
                        candidate.Name == GetString(request, "tool") && candidate.Namespace == GetString(request, "namespace"));
                    if (tool is not null && request["arguments"] is JsonObject arguments && GetString(request, "callId") is { } callId)
                    {
                        CodexToolCall call = new(threadId, turnId, callId, arguments.DeepClone().AsObject());
                        string text = await _toolQueue.ExecuteAsync(tool.ReadOnly && _options.AllowConcurrentReadOnlyTools,
                            () => tool.Execute(call, token), token).ConfigureAwait(false);
                        return text is null ? ToolReply("Tool failed", false) : ToolReply(text, true);
                    }
                }
                else if (method == "item/tool/requestUserInput" && _options.UserInputHandler is { } handler)
                {
                    return await AnswerQuestionsAsync(handler, request, threadId, turnId, token).ConfigureAwait(false);
                }
                else if (method == "mcpServer/elicitation/request" && _options.McpElicitationHandler is { } elicit)
                {
                    return await AnswerElicitationAsync(elicit, request, threadId, turnId, token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception)
        {
            // Never send local exception details or partial answers to the runtime.
        }

        return method switch
        {
            "item/tool/call" => ToolReply("Tool failed", false),
            "item/tool/requestUserInput" => new JsonObject { ["answers"] = new JsonObject() },
            _ => new JsonObject { ["action"] = "cancel", ["content"] = null, ["_meta"] = null },
        };
    }

    private static JsonObject ToolReply(string text, bool success) => new()
    {
        ["success"] = success,
        ["contentItems"] = new JsonArray(new JsonObject { ["type"] = "inputText", ["text"] = text }),
    };

    private async Task<JsonObject> AnswerQuestionsAsync(
        CodexUserInputHandler handler, JsonObject request, string threadId, string turnId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CodexQuestion[] questions = request["questions"]!.AsArray().Select(q => new CodexQuestion(
            q!["id"]!.GetValue<string>(), q["header"]!.GetValue<string>(), q["question"]!.GetValue<string>(),
            q["isOther"]?.GetValue<bool>() ?? false, q["isSecret"]?.GetValue<bool>() ?? false,
            q["options"]?.AsArray().Select(option => option!["label"]!.GetValue<string>()).ToArray() ?? [])).ToArray();
        if (questions.Length == 0 || questions.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != questions.Length)
        {
            throw new InvalidOperationException();
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_options.UserInputTimeout);
        CodexUserInputRequest prompt = new(threadId, turnId, request["itemId"]!.GetValue<string>(), Array.AsReadOnly(questions));
        IReadOnlyDictionary<string, string>? answers = await Task.Run(async () =>
            await handler(prompt, timeout.Token).ConfigureAwait(false), timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        JsonObject result = new();
        if (answers?.Count == questions.Length && answers.Keys.All(key => questions.Any(q => q.Id == key)))
        {
            foreach (CodexQuestion question in questions)
            {
                if (!answers.TryGetValue(question.Id, out string? answer) || string.IsNullOrWhiteSpace(answer)
                    || (!question.IsOther && question.Options.Count > 0 && !question.Options.Contains(answer, StringComparer.Ordinal)))
                {
                    throw new InvalidOperationException();
                }

                result[question.Id] = new JsonObject { ["answers"] = new JsonArray(JsonValue.Create(answer)) };
            }
        }

        return new JsonObject { ["answers"] = result };
    }

    private static async Task<JsonObject> AnswerElicitationAsync(
        CodexMcpElicitationHandler handler, JsonObject request, string threadId, string turnId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string server = request["serverName"]!.GetValue<string>();
        JsonObject? meta = request["_meta"]?.AsObject();
        if (string.IsNullOrWhiteSpace(server) || server == "codex_settings" || meta?.ContainsKey("codex_approval_kind") == true
            || GetString(meta, "codex_request_type") == "approval_request" || meta?["codex_strict_auto_review"] is not null
            || meta?["codex_sensitive_action"] is not null || meta?["_codex_apps"]?["connector_auth_failure"] is not null)
        {
            throw new InvalidOperationException();
        }

        JsonObject? form = null;
        Uri? url = null;
        string? id = GetString(request, "elicitationId");
        if (GetString(request, "mode") == "form" && request["requestedSchema"] is JsonObject schema &&
            ValidForm(schema))
        {
            form = schema;
        }
        else if (GetString(request, "mode") != "url" || string.IsNullOrEmpty(id)
            || !Uri.IsWellFormedUriString(GetString(request, "url"), UriKind.Absolute)
            || !Uri.TryCreate(GetString(request, "url"), UriKind.Absolute, out url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0)
        {
            throw new InvalidOperationException();
        }

        CodexMcpElicitationRequest prompt = new(threadId, turnId, server, request["message"]!.GetValue<string>(),
            form?.DeepClone().AsObject(), url, GetString(request, "environmentId"), id);
        CodexMcpElicitationResponse response = await handler(prompt, token).ConfigureAwait(false);
        if (response.Action is not ("accept" or "decline" or "cancel"))
        {
            throw new InvalidOperationException();
        }

        if (response.Action == "accept" && form is not null)
        {
            JsonObject answers = response.Content?.DeepClone().AsObject() ?? throw new InvalidOperationException();
            response = response with { Content = answers };
            if (form["required"]?.AsArray().Any(key => !answers.ContainsKey(key!.GetValue<string>())) == true
                || answers.Any(pair => form["properties"]![pair.Key] is not JsonObject field || !ValidAnswer(field, pair.Value)))
            {
                throw new InvalidOperationException();
            }
        }
        else if (response.Content is not null)
        {
            throw new InvalidOperationException();
        }

        return new JsonObject { ["action"] = response.Action, ["content"] = response.Content?.DeepClone(), ["_meta"] = null };
    }

    // Validate optional fields as well as required ones before presenting a prompt.
    internal static bool ValidForm(JsonObject schema)
    {
        if (GetString(schema, "type") != "object" || schema["properties"] is not JsonObject properties ||
            schema.Any(pair => pair.Key is not ("type" or "properties" or "required" or "$schema")))
        {
            return false;
        }

        HashSet<string> required = new(StringComparer.Ordinal);
        foreach (JsonNode? node in schema["required"]?.AsArray() ?? [])
        {
            if (node?.GetValue<string>() is not { } name || !properties.ContainsKey(name) || !required.Add(name))
            {
                return false;
            }
        }

        foreach ((string name, JsonNode? declaration) in properties)
        {
            if (declaration is not JsonObject field || !ValidAnswer(field, field["default"], !field.ContainsKey("default")))
            {
                return false;
            }

            string label = string.Concat((name + GetString(field, "title")).Where(char.IsLetterOrDigit));
            string[] sensitive = ["password", "passphrase", "secret", "token", "apikey", "privatekey", "creditcard"];
            if (sensitive.Any(word => label.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ValidAnswer(JsonObject field, JsonNode? value, bool omitted = false)
    {
        bool Only(params string[] keys) => field.All(pair =>
            pair.Key is "type" or "title" or "description" or "default" || keys.Contains(pair.Key, StringComparer.Ordinal));
        bool Count(int? length, string min, string max)
        {
            int lower = field[min]?.GetValue<int>() ?? 0;
            int upper = field[max]?.GetValue<int>() ?? int.MaxValue;
            return lower >= 0 && upper >= lower && (length is null || (length >= lower && length <= upper));
        }

        if (field.ContainsKey("title") && GetString(field, "title") is null ||
            field.ContainsKey("description") && GetString(field, "description") is null)
        {
            return false;
        }

        switch (GetString(field, "type"))
        {
            case "string":
                string? text = value?.GetValue<string>();
                if (text is null && !omitted)
                {
                    return false;
                }

                if (field["enum"] is not null || field["oneOf"] is not null)
                {
                    bool titled = field["oneOf"] is not null;
                    if (titled ? !Only("oneOf") : !Only("enum", "enumNames"))
                    {
                        return false;
                    }

                    HashSet<string> choices = FormChoices(field[titled ? "oneOf" : "enum"], titled);
                    if (field["enumNames"] is JsonArray names && (names.Count != choices.Count || names.Any(n => n?.GetValue<string>() is null)))
                    {
                        return false;
                    }

                    return choices.Count > 0 && (omitted || choices.Contains(text!));
                }

                return Only("minLength", "maxLength", "format") && Count(text?.EnumerateRunes().Count(), "minLength", "maxLength")
                    && ValidFormat(text, GetString(field, "format"));
            case "boolean":
                return Only() && (omitted || value is JsonValue b && b.TryGetValue<bool>(out _));
            case "number":
            case "integer":
                decimal min = field["minimum"]?.GetValue<decimal>() ?? decimal.MinValue;
                decimal max = field["maximum"]?.GetValue<decimal>() ?? decimal.MaxValue;
                if (!Only("minimum", "maximum") || min > max)
                {
                    return false;
                }

                return omitted || value?.GetValueKind() == System.Text.Json.JsonValueKind.Number
                    && decimal.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal number)
                    && (GetString(field, "type") == "number" || decimal.IsInteger(number))
                    && number >= min && number <= max;
            case "array":
                if (!Only("items", "minItems", "maxItems") || field["items"] is not JsonObject spec)
                {
                    return false;
                }

                bool named = spec["anyOf"] is not null;
                if (named ? spec.Count != 1 : spec.Count != 2 || GetString(spec, "type") != "string")
                {
                    return false;
                }

                HashSet<string> allowed = FormChoices(spec[named ? "anyOf" : "enum"], named);
                JsonArray? items = value?.AsArray();
                return allowed.Count > 0 && Count(items?.Count, "minItems", "maxItems")
                    && (omitted || items?.All(item => item is not null && allowed.Contains(item.GetValue<string>())) == true);
            default:
                return false;
        }
    }

    private static HashSet<string> FormChoices(JsonNode? options, bool titled)
    {
        HashSet<string> choices = new(StringComparer.Ordinal);
        foreach (JsonNode? option in options?.AsArray() ?? [])
        {
            if (titled && (option is not JsonObject { Count: 2 } obj || GetString(obj, "title") is null))
            {
                return [];
            }

            string? text = (titled ? option?["const"] : option)?.GetValue<string>();
            if (text is null || !choices.Add(text))
            {
                return [];
            }
        }

        return choices;
    }

    private static bool ValidFormat(string? text, string? format)
        => format switch
        {
            null => true,
            "email" => text is null || System.Net.Mail.MailAddress.TryCreate(text, out var email) && email.Address == text,
            "uri" => text is null || Uri.IsWellFormedUriString(text, UriKind.Absolute),
            "date" => text is null || DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _),
            "date-time" => text is null || DateTimeOffset.TryParseExact(text,
                ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) && (text.EndsWith('Z') || text.Length >= 25 && text[^6] is '+' or '-'),
            _ => false,
        };
}

// Readers may share the last writer's barrier. Each writer waits for all earlier work.
internal sealed class CodexToolQueue
{
    private readonly object _gate = new();
    private readonly List<Task> _readers = [];
    private Task _writer = Task.CompletedTask;

    internal async Task<string> ExecuteAsync(bool readOnly, Func<ValueTask<string>> execute, CancellationToken token)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task pending;
        lock (_gate)
        {
            pending = _writer;
            if (readOnly)
            {
                _readers.RemoveAll(task => task.IsCompleted);
                _readers.Add(done.Task);
            }
            else
            {
                pending = Task.WhenAll([_writer, .. _readers]);
                _readers.Clear();
                _writer = done.Task;
            }
        }

        try
        {
            await Task.Yield();
            await pending.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await execute().ConfigureAwait(false);
        }
        finally
        {
            done.TrySetResult();
        }
    }
}
