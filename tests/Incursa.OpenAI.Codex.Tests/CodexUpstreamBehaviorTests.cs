using System.Text.Json.Nodes;
using System.Threading.Channels;
using Incursa.OpenAI.Codex.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Incursa.OpenAI.Codex.Tests;

public sealed class CodexUpstreamBehaviorTests
{
    private readonly ScriptedCodexProcess _process = new();
    private readonly Channel<JsonObject> _replies = Channel.CreateUnbounded<JsonObject>();
    private readonly List<JsonObject> _requests = [];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static JsonObject Json(string source) => JsonNode.Parse(source)!.AsObject();

    private CodexClient Client(Func<string, JsonObject>? respond = null, Action<CodexClientOptions>? configure = null)
    {
        _process.StdIn.LineWritten = line =>
        {
            JsonObject request = Json(line);
            if (request["id"] is not { } id)
            {
                return;
            }

            if (request["method"] is not { } method)
            {
                _replies.Writer.TryWrite(request);
                return;
            }

            _requests.Add(request);
            JsonObject result = method.ToString() switch
            {
                "initialize" => Json("""{"userAgent":"codex/1.2.3 (Linux) client/9.0"}"""),
                "thread/start" or "thread/resume" or "thread/fork" => Json("""{"thread":{"id":"t","status":{"type":"idle"}}}"""),
                "turn/start" => Json("""{"turn":{"id":"a","status":"inProgress"}}"""),
                _ => respond?.Invoke(method.ToString()) ?? new JsonObject(),
            };
            if (result.ContainsKey("error"))
            {
                result["id"] = id.ToString();
                _process.EnqueueStdout(result);
            }
            else
            {
                _process.EnqueueStdout(TestJson.Response(id.ToString(), result));
            }
        };
        CodexClientOptions options = new()
        {
            ProcessLauncher = new ScriptedCodexProcessLauncher { Factory = _ => _process },
            CodexPathOverride = "codex",
        };
        configure?.Invoke(options);
        return new CodexClient(options);
    }

    private JsonObject Parameters(string method) => _requests.Last(r => r["method"]!.ToString() == method)["params"]!.AsObject();

    private void Notify(string method, string json) => _process.EnqueueStdout(TestJson.Notification(method, Json(json)));

    private void Finish() => Notify("turn/completed", """{"threadId":"t","turn":{"id":"a","status":"completed","items":[]}}""");

    private async Task<JsonObject> CallbackAsync(string method, string json, int id = 4)
    {
        JsonObject request = TestJson.Message(method, Json(json));
        request["id"] = id;
        _process.EnqueueStdout(request);
        JsonObject response = await _replies.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(id, response["id"]!.GetValue<int>());
        return response["result"]!.AsObject();
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0032")]
    public async Task SavedThreads_ConfirmDeletionAndPreserveTagsOnFailure()
    {
        bool fail = true;
        await using CodexClient client = Client(method => method == "thread/delete" && fail
            ? TestJson.ErrorResponse("placeholder", -32600, "denied") : new JsonObject());
        client.ThreadTags.Set("t", "Work", "Work", "one");
        client.ThreadTags.Set("other", "work");
        Assert.Equal(["Work", "one"], client.ThreadTags.Get("t"));
        Assert.Equal(["t"], client.ThreadTags.Find("Work"));
        CodexThreadListResult page = new() { Threads = [new() { Id = "other" }, new() { Id = "t" }] };
        Assert.Equal("t", Assert.Single(client.ThreadTags.Find("Work", page)).Id);
        await Assert.ThrowsAsync<ArgumentException>(() => client.DeleteThreadAsync("t", false));
        Assert.Empty(_requests);
        Assert.Equal("name", (await client.SetThreadNameAsync("t", "name")).Name);
        Assert.Equal("name", Parameters("thread/name/set")["name"]!.ToString());
        await Assert.ThrowsAsync<CodexInvalidRequestException>(() => client.DeleteThreadAsync("t", true));
        Assert.NotEmpty(client.ThreadTags.Get("t"));
        fail = false;
        await client.DeleteThreadAsync("t", true);
        Assert.Empty(client.ThreadTags.Get("t"));
        Assert.Single(client.ThreadTags.Get("other"));
        Assert.Equal("t", Parameters("thread/delete")["threadId"]!.ToString());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0051")]
    public async Task History_UsesFullItemsAndRevisionGuard()
    {
        await using CodexClient client = Client(method => method switch
        {
            "thread/turns/list" => Json("""{"data":[{"id":"a","itemsView":"full","rootTurnId":"r","clientTurnId":"c","startedAt":10,"durationMs":12,"items":[{"type":"userMessage","content":[{"type":"image","fileId":"file","detail":"high"}]}]}],"nextCursor":"next","itemsRevision":"rev"}"""),
            "thread/readState/update" => Json("""{"readState":{"revision":"r2","firstUnread":{"type":"turn","turnId":"a"}}}"""),
            _ => throw new InvalidOperationException(),
        });
        CodexThreadTurnListResult page = await client.ListThreadTurnsAsync("t", new() { Limit = 2, Cursor = "c", SortDirection = CodexThreadSortDirection.Asc });
        Assert.Equal("next", page.NextCursor);
        Assert.Equal("rev", page.ItemsRevision);
        CodexTurnRecord turn = Assert.Single(page.Turns);
        Assert.Equal("r", turn.RootTurnId);
        Assert.Equal("c", turn.ClientTurnId);
        Assert.Equal(12, turn.DurationMs);
        Assert.Equal("file", Assert.IsType<CodexImageInput>(Assert.Single(Assert.IsType<CodexUserMessageItem>(Assert.Single(turn.Items)).Content)).FileId);
        Assert.True(JsonNode.DeepEquals(Json("""{"threadId":"t","cursor":"c","limit":2,"sortDirection":"asc","itemsView":"full"}"""), Parameters("thread/turns/list")));
        CodexThreadReadState state = await client.UpdateThreadReadStateAsync("t", false, "r1");
        Assert.Equal("a", state.FirstUnreadTurnId);
        Assert.Equal("r1", Parameters("thread/readState/update")["expectedRevision"]!.ToString());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0048")]
    public async Task Unarchive_ResumesOnceAndPreservesOrderedQueuedInput()
    {
        await using CodexClient client = Client(method => method switch
        {
            "thread/unarchive" => Json("""{"thread":{"id":"t","status":{"type":"notLoaded"}}}"""),
            "turn/settings/update" => Json("""{"status":"applied"}"""),
            _ => new JsonObject(),
        });
        CodexThread thread = await client.UnarchiveThreadAsync("t");
        await thread.QueueContextAsync("trusted");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thread.RunAsync("unused", cancellationToken: new CancellationToken(true)));
        CodexTurn turn = await thread.StartTurnAsync([new CodexImageInput { FileId = "file" }, new CodexTextInput { Text = "query" }]);
        JsonArray input = Parameters("turn/start")["input"]!.AsArray();
        Assert.Equal("trusted", input[0]!["text"]!.ToString());
        Assert.Equal("file", input[1]!["fileId"]!.ToString());
        Assert.Equal("query", input[2]!["text"]!.ToString());
        Assert.True(await turn.SetModelAsync("model"));
        Assert.True(JsonNode.DeepEquals(Json("""{"threadId":"t","turnId":"a","model":"model"}"""), Parameters("turn/settings/update")));
        await Assert.ThrowsAsync<CodexInvalidRequestException>(() => thread.AddContextAsync("busy"));
        Finish();
        await turn.RunAsync().WaitAsync(Timeout);
        await thread.StartTurnAsync("again");
        Assert.Single(Parameters("turn/start")["input"]!.AsArray());
        Assert.Single(_requests, request => request["method"]!.ToString() == "thread/resume");
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0032")]
    public async Task AddContext_RequiresIdleStatusAndSendsOnlyToolOutput()
    {
        bool idle = false;
        await using CodexClient client = Client(method => method == "thread/read"
            ? Json(idle ? """{"thread":{"id":"t","status":{"type":"idle"}}}""" : """{"thread":{"id":"t","status":{"type":"active"}}}""")
            : new JsonObject());
        CodexThread thread = await client.StartThreadAsync();
        await Assert.ThrowsAsync<CodexInvalidRequestException>(() => thread.AddContextAsync("text"));
        idle = true;
        await thread.AddContextAsync("text");
        Assert.True(JsonNode.DeepEquals(Json("""{"threadId":"t","items":[{"type":"function_call_output","name":"add_context","output":"text"}]}"""), Parameters("thread/inject_items")));
        Assert.DoesNotContain(_requests, r => r["method"]!.ToString() == "turn/start");
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0048")]
    public async Task TurnOptions_PreserveExplicitNullAndLineageThroughMerge()
    {
        await using CodexClient client = Client();
        CodexThread thread = await client.StartThreadAsync(new()
        {
            ServiceTier = CodexServiceTier.Fast, WebSearchMode = CodexWebSearchMode.Indexed,
            ModelReasoningEffort = CodexReasoningEffort.Ultra, BaseInstructions = "base", DeveloperInstructions = "guide",
        });
        Assert.Equal("1.2.3", client.Metadata!.ServerInfo!.Version);
        JsonObject start = Parameters("thread/start");
        Assert.Equal("indexed", start["config"]!["web_search"]!.ToString());
        Assert.Equal("ultra", start["config"]!["model_reasoning_effort"]!.ToString());
        Assert.Equal("guide", start["developerInstructions"]!.ToString());
        await thread.StartTurnAsync([new CodexExternalMessageInput { ToolName = "info", Content = "data", Retain = true, Kind = "toolResult" }],
            new() { ServiceTier = null, Effort = CodexReasoningEffort.Persistent, RootTurnId = "r", ParentTurnId = "p", ClientUserMessageId = "u", DisabledPluginIds = [] });
        JsonObject turn = Parameters("turn/start");
        Assert.True(turn.ContainsKey("serviceTier"));
        Assert.Null(turn["serviceTier"]);
        Assert.Equal("persistent", turn["effort"]!.ToString());
        Assert.Equal("p", turn["parentTurnId"]!.ToString());
        Assert.Equal("r", turn["rootTurnId"]!.ToString());
        Assert.Equal("u", turn["clientUserMessageId"]!.ToString());
        Assert.Empty(turn["disabledPluginIds"]!.AsArray());
        Assert.True(turn["toolOutput"]!["retain"]!.GetValue<bool>());
        Assert.False(CodexProtocol.BuildThreadStartParams(new()).ContainsKey("serviceTier"));
        Assert.True(CodexProtocol.BuildThreadResumeParams("t", new() { ServiceTier = null }).ContainsKey("serviceTier"));
        Assert.False(CodexProtocol.BuildThreadListParams(new()).ContainsKey("sectionId"));
        JsonObject list = CodexProtocol.BuildThreadListParams(new()
        {
            SectionId = null, IncludedThreadIds = ["t"], ExcludedThreadIds = ["x"], CurrentAccountOnly = true,
            ModelProviders = [], Originators = ["sdk"], SortKey = CodexThreadSortKey.RecencyAt,
        });
        Assert.True(JsonNode.DeepEquals(Json("""{"sectionId":null,"includedThreadIds":["t"],"excludedThreadIds":["x"],"currentAccountOnly":true,"modelProviders":[],"originators":["sdk"],"sortKey":"recency_at"}"""), list));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0036")]
    public async Task Retry_ReplacesStaleAnswerAndKeepsLatestUsageAndDiff()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        Notify("turn/completed", """{"threadId":"t","turn":{"id":"other","status":"completed"}}""");
        Notify("item/completed", """{"turnId":"a","item":{"id":"old","type":"agentMessage","phase":"final_answer","text":"old"}}""");
        Notify("error", """{"turnId":"a","willRetry":true,"error":{"message":"transient"}}""");
        Notify("turn/diff/updated", """{"turnId":"a","diff":"first"}""");
        Notify("turn/diff/updated", """{"turnId":"a","diff":"last"}""");
        Notify("thread/tokenUsage/updated", """{"turnId":"a","tokenUsage":{"last":{"inputTokens":100,"cachedInputTokens":10,"cacheWriteInputTokens":20,"outputTokens":5}}}""");
        Notify("item/completed", """{"turnId":"a","item":{"type":"agentMessage","phase":"partial_answer","text":"progress"}}""");
        Notify("item/completed", """{"turnId":"a","item":{"id":"new","type":"agentMessage","text":"replacement"}}""");
        Finish();
        CodexRunResult run = await turn.RunAsync().WaitAsync(Timeout);
        Assert.Equal("replacement", run.FinalResponse);
        Assert.Equal("last", run.Diff);
        Assert.Equal(0.00015m, new CodexModelRates(1, 1, 2, 6).EstimateCost(run.Usage!.Last));
        CodexTurnResult detailed = await turn.RunToResultAsync().WaitAsync(Timeout);
        Assert.Equal(run.FinalResponse, detailed.FinalResponseText);
        Assert.Equal("last", detailed.Diff);
        Assert.Null(detailed.Error);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0037")]
    public async Task FailedCompletion_ThrowsFromRunAndTextStreamAndPreservesClassification()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        Notify("item/agentMessage/delta", """{"turnId":"a","delta":"text"}""");
        Notify("turn/completed", """{"threadId":"t","turn":{"id":"a","status":"failed","error":{"message":"failed","codexErrorInfo":{"policy":"denied"},"additionalDetails":"details"}}}""");
        CodexTurnFailedException error = await Assert.ThrowsAsync<CodexTurnFailedException>(() => turn.RunAsync().WaitAsync(Timeout));
        Assert.Equal("denied", error.Error!.CodexErrorInfo!["policy"]!.ToString());
        Assert.Equal("details", (await turn.RunToResultAsync()).Error!.AdditionalDetails);
        await using IAsyncEnumerator<string> iterator = turn.StreamTextAsync().GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        Assert.Equal("text", iterator.Current);
        await Assert.ThrowsAsync<CodexTurnFailedException>(() => iterator.MoveNextAsync().AsTask());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0045")]
    public async Task StructuredOutput_RepairsLocallyOnceWithoutChangingTheTranscript()
    {
        await using CodexClient client = Client();
        CodexThread thread = await client.StartThreadAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => thread.StartTurnAsync("\uFEFF\u0085"));
        await Assert.ThrowsAsync<ArgumentException>(() => thread.StartTurnAsync("bad", new() { OutputSchema = new JsonArray() }));
        int calls = 0;
        Task<CodexStructuredRunResult<Answer>> pending = thread.RunStructuredAsync<Answer>("parse", repair: (original, _, _) =>
        {
            calls++;
            Assert.Equal("broken", original);
            return ValueTask.FromResult("""{"value":12}""");
        });
        Notify("turn/completed", """{"threadId":"t","turn":{"id":"a","status":"completed","items":[{"type":"agentMessage","phase":"final_answer","text":"broken"}]}}""");
        CodexStructuredRunResult<Answer> result = await pending.WaitAsync(Timeout);
        Assert.Equal(12, result.Output.Value);
        Assert.True(result.Repaired);
        Assert.Equal("broken", result.Run.FinalResponse);
        Assert.Equal(1, calls);
        Assert.False(Parameters("turn/start")["outputSchema"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Single(_requests, request => request["method"]!.ToString() == "turn/start");
    }

    private sealed record Answer(int Value);

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0021")]
    public async Task Tools_ScopeCallbacksAndRejectUnknownFunctionsWithoutLeakingErrors()
    {
        await using CodexClient client = Client();
        CodexFunctionTool tool = new("lookup", "Find a value", Json("""{"type":"object"}"""),
            (call, _) => ValueTask.FromResult(call.Arguments["value"]!.GetValue<string>()))
        {
            Namespace = "catalog", NamespaceDescription = "Read catalog", DeferLoading = true,
        };
        CodexThreadOptions options = new() { Tools = [tool] };
        await client.StartThreadAsync(options);
        JsonNode group = Parameters("thread/start")["dynamicTools"]![0]!;
        Assert.Equal("namespace", group["type"]!.ToString());
        Assert.True(group["tools"]![0]!["deferLoading"]!.GetValue<bool>());
        Assert.Throws<ArgumentException>(() => CodexAppServerTransport.BuildToolDefinitions([tool, tool]));
        Assert.Throws<ArgumentException>(() => CodexAppServerTransport.BuildToolDefinitions([tool with { Namespace = null }]));
        CodexThread thread = await client.ResumeThreadAsync("t", options);
        Assert.Equal("lookup", Parameters("thread/resume")["dynamicToolRegistrations"]![0]!["name"]!.ToString());
        await thread.StartTurnAsync("test");
        const string call = """{"threadId":"t","turnId":"a","namespace":"catalog","tool":"lookup","callId":"call","arguments":{"value":"result"}}""";
        JsonObject result = await CallbackAsync("item/tool/call", call);
        Assert.Equal("result", result["contentItems"]![0]!["text"]!.ToString());
        JsonObject failure = await CallbackAsync("item/tool/call", call.Replace("catalog", "other", StringComparison.Ordinal), 5);
        Assert.False(failure["success"]!.GetValue<bool>());
        Assert.Equal("Tool failed", failure["contentItems"]![0]!["text"]!.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() => client.RunIsolatedAsync("test", [tool], "base", "guide"));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0021")]
    public async Task ToolQueue_SharesReadsAndExcludesWriters()
    {
        CodexToolQueue queue = new();
        TaskCompletionSource<string> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> read = queue.ExecuteAsync(true, () => new(release.Task), default);
        Assert.Equal("parallel", await queue.ExecuteAsync(true, () => new("parallel"), default).WaitAsync(Timeout));
        Task<string> write = queue.ExecuteAsync(false, () => new("exclusive"), default);
        Task<string> later = queue.ExecuteAsync(true, () => new("later"), default);
        Assert.False(write.IsCompleted);
        Assert.False(later.IsCompleted);
        release.SetResult("done");
        Assert.Equal(["done", "exclusive", "later"], await Task.WhenAll(read, write, later).WaitAsync(Timeout));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0021")]
    public async Task Prompts_ValidateQuestionOptionsAndSeparateApprovalRequests()
    {
        int prompts = 0;
        await using CodexClient client = Client(configure: options =>
        {
            options.UserInputHandler = (request, _) => new(new Dictionary<string, string> { [request.Questions.Single().Id] = "ok" });
            options.McpElicitationHandler = (_, _) =>
            {
                prompts++;
                return new(new CodexMcpElicitationResponse("accept", Json("""{"confirm":true}""")));
            };
        });
        await (await client.StartThreadAsync()).StartTurnAsync("test");
        Assert.True(Parameters("thread/start")["config"]!["features.default_mode_request_user_input"]!.GetValue<bool>());
        const string input = """{"threadId":"t","turnId":"a","itemId":"i","questions":[{"id":"q","header":"Choose","question":"Proceed?","options":[{"label":"ok"}]}]}""";
        Assert.Equal("ok", (await CallbackAsync("item/tool/requestUserInput", input))["answers"]!["q"]!["answers"]![0]!.ToString());
        Assert.Empty((await CallbackAsync("item/tool/requestUserInput", input.Replace("ok", "stop", StringComparison.Ordinal), 5))["answers"]!.AsObject());
        const string form = """{"threadId":"t","turnId":"a","mode":"form","message":"Proceed?","serverName":"demo","requestedSchema":{"type":"object","properties":{"confirm":{"type":"boolean"}}}}""";
        Assert.Equal("accept", (await CallbackAsync("mcpServer/elicitation/request", form, 6))["action"]!.ToString());
        Assert.Equal("cancel", (await CallbackAsync("mcpServer/elicitation/request", form.Replace("demo", "codex_settings", StringComparison.Ordinal), 7))["action"]!.ToString());
        Assert.Equal("cancel", (await CallbackAsync("mcpServer/elicitation/request", form.Replace("confirm", "apiKey", StringComparison.Ordinal), 8))["action"]!.ToString());
        Assert.Equal(1, prompts);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0020")]
    public async Task McpStatus_ProjectsSafeInventoryAndSanitizesFailures()
    {
        bool fail = false;
        await using CodexClient client = Client(_ => fail ? TestJson.ErrorResponse("id", -32600, "secret") :
            Json("""{"data":[{"name":"demo","authStatus":"oAuth","runtimeStatus":"connected","tools":{"z":{},"a":{}},"serverCapabilities":{"tools":{},"secret":{}},"toolsError":"secret","httpUrl":"secret"}],"nextCursor":"opaque"}"""));
        CodexMcpServerStatusPage page = await client.ListMcpServerStatusAsync(new() { ThreadId = "t", Cursor = "start", Limit = 1, ServerName = "demo", ConnectorId = "app", EnvironmentId = "env" });
        Assert.True(client.Capabilities!.SupportsMcpServerStatus);
        Assert.Equal("env", Parameters("mcpServerStatus/list")["environmentId"]!.ToString());
        Assert.Equal("app", Parameters("mcpServerStatus/list")["connectorId"]!.ToString());
        Assert.Equal("demo", Parameters("mcpServerStatus/list")["serverName"]!.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListMcpServerStatusAsync(new() { EnvironmentId = "env" }));
        CodexMcpServerStatus status = Assert.Single(page.Servers);
        Assert.Equal(["a", "z"], status.Tools);
        Assert.Equal(["tools"], status.Capabilities);
        Assert.True(status.ToolDiscoveryFailed);
        Assert.Equal("opaque", page.NextCursor);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(page), StringComparison.Ordinal);
        Assert.Equal("toolsAndAuthOnly", Parameters("mcpServerStatus/list")["detail"]!.ToString());
        fail = true;
        CodexInvalidRequestException error = await Assert.ThrowsAsync<CodexInvalidRequestException>(() => client.ListMcpServerStatusAsync());
        Assert.DoesNotContain("secret", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-TRANSPORT-0247")]
    public async Task QueueFull_ReplaysOnlyTheExactPreEnqueueRejection()
    {
        int calls = 0;
        await using CodexClient client = Client(_ => ++calls == 1
            ? TestJson.ErrorResponse("id", -32001, "Server overloaded; retry later.")
            : TestJson.ErrorResponse("id", -32001, "other failure"));
        await Assert.ThrowsAnyAsync<CodexJsonRpcException>(() => client.ArchiveThreadAsync("t"));
        Assert.Equal(2, calls);
        Assert.Equal("t", Parameters("thread/archive")["threadId"]!.ToString());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-API-0214")]
    public async Task ChildUpdates_CollapseDuplicateActivity()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        const string item = """{"turnId":"a","item":{"type":"subAgentActivity","id":"i","agentThreadId":"child","kind":"completed"}}""";
        Notify("item/started", item);
        Notify("item/completed", item);
        Finish();
        List<CodexSubAgentUpdate> updates = [];
        await foreach (CodexSubAgentUpdate update in turn.StreamSubAgentEventsAsync())
        {
            updates.Add(update);
        }

        Assert.Equal("child", Assert.Single(updates).AgentThreadId);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-API-0214")]
    public void Protocol_ParsesItemMetadataAndDiscovery()
    {
        CodexItemCompletedEvent item = Assert.IsType<CodexItemCompletedEvent>(CodexProtocol.ParseThreadEvent(
            Json("""{"method":"item/completed","params":{"contentTokenCount":8,"item":{"id":"i","type":"agentMessage","phase":"partial_answer","startedAtMs":11}}}""")));
        Assert.Equal(8, item.ContentTokenCount);
        Assert.Equal(11, item.Item.StartedAtMs);
        Assert.Equal(CodexMessagePhase.PartialAnswer, Assert.IsType<CodexAgentMessageItem>(item.Item).Phase);
        Assert.Null(CodexResultHelpers.SelectFinalResponse([item.Item]));
        Assert.Equal("id", Assert.IsType<CodexImageGenerationItem>(CodexProtocol.ParseThreadItem(
            Json("""{"type":"imageGeneration","fileId":"id","generationId":"g","imageMetadata":{}}"""))).FileId);
        Assert.Single(Assert.IsType<CodexWebSearchItem>(CodexProtocol.ParseThreadItem(Json("""{"type":"web_search","results":[{}]}"""))).Results!);
        Assert.Equal("tool", Assert.IsType<CodexToolCallItem>(CodexProtocol.ParseThreadItem(Json("""{"type":"tool_call","tool":"tool"}"""))).Tool);
        Assert.Equal("value", Assert.IsType<CodexFunctionCallOutputItem>(CodexProtocol.ParseThreadItem(Json("""{"type":"function_call_output","output":"value"}"""))).Output!.ToString());
        Assert.Equal("available", CodexProtocol.ParseModel(Json("""{"availableAccessPrograms":{"daybreakAvailability":"available"}}""")).DaybreakAvailability);
        Assert.Equal("provider", CodexProtocol.BuildModelListParams(new() { ModelProvider = "provider" })["modelProvider"]!.ToString());
        CodexAccountReadResult read = CodexProtocol.ParseAccountReadResult(Json("""{"userId":"u","account":{"type":"chatgpt","workspaceName":"team","planType":"sci_plus"}}"""));
        CodexAccount account = read.Account!;
        Assert.Equal("team", account.WorkspaceName);
        Assert.Equal("u", read.UserId);
        Assert.Equal(CodexPlanType.SciPlus, account.PlanType);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-DI-0267")]
    public async Task DependencyInjection_UsesRegisteredHandlersAndLauncher()
    {
        ServiceCollection services = new();
        services.AddSingleton<ICodexProcessLauncher>(new ScriptedCodexProcessLauncher());
        services.AddSingleton<CodexUserInputHandler>((_, _) => new());
        services.AddSingleton<CodexMcpElicitationHandler>((_, _) => new(new CodexMcpElicitationResponse("cancel")));
        services.AddCodex();
        await using ServiceProvider provider = services.BuildServiceProvider();
        CodexClientOptions options = provider.GetRequiredService<CodexClient>().Options;
        Assert.Same(provider.GetRequiredService<ICodexProcessLauncher>(), options.ProcessLauncher);
        Assert.Same(provider.GetRequiredService<CodexUserInputHandler>(), options.UserInputHandler);
        Assert.Same(provider.GetRequiredService<CodexMcpElicitationHandler>(), options.McpElicitationHandler);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0020")]
    public async Task Account_ValidatesEphemeralStorageBeforeSubmittingAnExplicitKey()
    {
        await using CodexClient client = Client(_ => Json("""{"config":{"cli_auth_credentials_store":"file"}}"""),
            options => options.ApiKey = "test");
        await Assert.ThrowsAsync<CodexInvalidRequestException>(() => client.InitializeAsync());
        Assert.DoesNotContain(_requests, r => r["method"]!.ToString() == "account/login/start");
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0020")]
    public async Task Account_PreservesProviderAndUsageFields()
    {
        await using CodexClient client = Client(method => method switch
        {
            "account/login/start" => Json("""{"type":"amazonBedrock"}"""),
            "account/read" => Json("""{"account":{"type":"amazonBedrock","usesCodexManagedCredentials":true}}"""),
            "account/rateLimits/read" => Json("""{"ordinaryUsageAllowed":true,"accountId":"account","rateLimits":{"limitId":"main","spendControlReached":false,"individualLimit":{"unit":"usd"}}}"""),
            _ => throw new InvalidOperationException(),
        });
        await client.LoginWithBedrockApiKeyAsync("key", "region", "amazon-bedrock-runtime");
        Assert.Equal("amazon-bedrock-runtime", Parameters("account/login/start")["providerId"]!.ToString());
        await client.LoginWithBedrockAccessKeysAsync("key", "secret", "region", "token");
        Assert.Equal("token", Parameters("account/login/start")["sessionToken"]!.ToString());
        Assert.Equal(CodexAuthMode.AmazonBedrock, (await client.GetAccountAsync()).Account!.AuthMode);
        CodexAccountRateLimitsResult result = await client.GetAccountRateLimitsAsync();
        Assert.True(result.OrdinaryUsageAllowed);
        Assert.Equal("account", result.AccountId);
        Assert.False(Assert.Single(result.RateLimits).SpendControlReached);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0013")]
    public async Task RoleConfiguration_CleansUpAfterDisposal()
    {
        await using CodexClient client = Client(configure: options =>
        {
            options.SubAgents = new Dictionary<string, CodexSubAgentDefinition>
            {
                ["reviewer"] = new("Check changes") { Instructions = "Read only", ReasoningEffort = CodexReasoningEffort.High },
            };
        });
        await client.InitializeAsync();
        ScriptedCodexProcessLauncher launcher = Assert.IsType<ScriptedCodexProcessLauncher>(client.Options.ProcessLauncher);
        string value = Assert.Single(launcher.StartInfos.Single().Arguments, a => a.StartsWith("agents.reviewer.config_file=", StringComparison.Ordinal));
        string file = JsonNode.Parse(value.Split('=', 2)[1])!.GetValue<string>();
        Assert.Contains("model_reasoning_effort = \"high\"", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        await client.DisposeAsync();
        Assert.False(File.Exists(file));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0037")]
    public async Task InvalidOutput_RetainsOriginalAndRepairFailures()
    {
        await using CodexClient client = Client();
        CodexThread thread = await client.StartThreadAsync();
        Task<CodexStructuredRunResult<Answer>> pending = thread.RunStructuredAsync<Answer>("prompt", repair: (_, _, _) => new("{}"));
        Finish();
        CodexOutputParseException error = await Assert.ThrowsAsync<CodexOutputParseException>(() => pending.WaitAsync(Timeout));
        Assert.Null(error.Run.FinalResponse);
        Assert.IsType<System.Text.Json.JsonException>(error.InnerException);
        Assert.IsType<System.Text.Json.JsonException>(error.RepairError);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-TRANSPORT-0249")]
    public async Task Exec_RejectsAppServerOnlyOperationsBeforeStartingTurns()
    {
        await using CodexClient client = Client(configure: options => options.BackendSelection = CodexBackendSelection.Exec);
        await Assert.ThrowsAsync<CodexCapabilityNotSupportedException>(() => client.ListMcpServerStatusAsync());
        await Assert.ThrowsAsync<CodexCapabilityNotSupportedException>(() => client.DeleteThreadAsync("t", true));
        await Assert.ThrowsAsync<CodexCapabilityNotSupportedException>(() => client.ListThreadTurnsAsync("t"));
        CodexThread thread = await client.StartThreadAsync();
        await Assert.ThrowsAsync<CodexCapabilityNotSupportedException>(() => thread.AddContextAsync("test"));
        Assert.Empty(_requests);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0036")]
    public async Task Summary_SelectsReplacementWithoutDroppingStreamedItems()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        Notify("item/completed", """{"turnId":"a","item":{"id":"one","type":"agentMessage","phase":"final_answer","text":"old"}}""");
        Notify("item/completed", """{"turnId":"a","item":{"id":"two","type":"agentMessage","text":"new"}}""");
        Notify("turn/completed", """{"turn":{"id":"a","status":"completed","itemsView":"summary","items":[{"id":"two","type":"agentMessage","text":"new"}]}}""");
        CodexRunResult run = await turn.RunAsync().WaitAsync(Timeout);
        Assert.Equal("new", run.FinalResponse);
        Assert.Equal(["one", "two"], run.Items.Select(i => i.Id));
        CodexTurnResult detailed = await turn.RunToResultAsync().WaitAsync(Timeout);
        Assert.Equal(run.FinalResponse, detailed.FinalResponseText);
        Assert.Equal(run.Items, detailed.Items);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-API-0214")]
    public void Display_ExposesSummariesAndAllowsRedaction()
    {
        CodexThreadItem reasoning = CodexProtocol.ParseThreadItem(Json("""{"type":"reasoning","content":["private"],"summary":["first","next"]}"""));
        Assert.Equal("first\nnext", reasoning.GetDisplayText());
        CodexThreadItem error = CodexProtocol.ParseThreadItem(Json("""{"type":"error","message":"notice","severity":"warning"}"""));
        Assert.Null(error.GetDisplayText((text, metadata) => metadata.Severity == "warning" ? null : text));
        CodexWebSearchItem search = Assert.IsType<CodexWebSearchItem>(CodexProtocol.ParseThreadItem(Json("""{"type":"web_search","call_id":"call"}""")));
        Assert.Equal("call", search.CallId);
        Assert.Null(search.GetDisplayText());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0020")]
    public async Task Account_SubmitsExplicitKeyAfterEphemeralStorageIsConfirmed()
    {
        await using CodexClient client = Client(method => method switch
        {
            "config/read" => Json("""{"config":{"cli_auth_credentials_store":"ephemeral"}}"""),
            "account/login/start" => Json("""{"type":"apiKey"}"""),
            _ => throw new InvalidOperationException(),
        }, options => options.ApiKey = "test");
        await client.InitializeAsync();
        Assert.Equal("test", Parameters("account/login/start")["apiKey"]!.ToString());
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0021")]
    public void Tools_RequireIsolationEvidenceAndValidatePromptConstraints()
    {
        JsonObject thread = Json("""{"id":"t","ephemeral":true,"environments":[],"turns":[],"status":{"type":"idle"}}""");
        JsonObject response = Json("""{"isolatedDynamicTools":true,"instructionSources":[]}""");
        CodexAppServerTransport.ValidateIsolation(response, thread);
        thread["path"] = "saved";
        Assert.Throws<CodexInvalidRequestException>(() => CodexAppServerTransport.ValidateIsolation(response, thread));
        thread.Remove("path");
        response.Remove("instructionSources");
        Assert.Throws<CodexInvalidRequestException>(() => CodexAppServerTransport.ValidateIsolation(response, thread));
        Assert.True(CodexAppServerTransport.ValidForm(Json("""{"type":"object","properties":{"day":{"type":"string","format":"date","default":"2026-01-01"}}}""")));
        Assert.False(CodexAppServerTransport.ValidForm(Json("""{"type":"object","properties":{"a":{"type":"integer","minimum":2,"default":1}}}""")));
        Assert.False(CodexAppServerTransport.ValidForm(Json("""{"type":"object","properties":{"a":{"type":"string","pattern":"unknown"}}}""")));
        Assert.False(CodexAppServerTransport.ValidForm(Json("""{"type":"object","properties":{"a":{"type":"string","enum":["x","x"]}}}""")));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0036")]
    public void Costs_ExcludeOverlapsAndReportMissingRatesAndCounterResets()
    {
        CodexCostGroup model = new("test");
        CodexTokenUsageBreakdown counts = new() { InputTokens = 10, CachedInputTokens = 2, OutputTokens = 5, ReasoningOutputTokens = 3 };
        Dictionary<CodexCostGroup, CodexTokenUsageBreakdown> start = new();
        Dictionary<CodexCostGroup, CodexTokenUsageBreakdown> end = new() { [model] = counts };
        CodexCostInterval parent = new("t", start, end);
        CodexCostInterval child = parent with { ThreadId = "child", Disjoint = true };
        CodexCostEstimate estimate = CodexCostEstimate.Calculate(parent, _ => new(2, 1, 3), [child, child, parent]);
        Assert.Equal(0.000066m, estimate.EstimatedUsd);
        Assert.Equal(estimate.EstimatedUsd, estimate.ByModel["test"]);
        Assert.Equal(0.000033m, estimate.ByThread["t"]);
        Assert.Equal(["overlap", "overlap"], estimate.Warnings.Select(w => w.Reason));
        Assert.Equal("missing_rate", Assert.Single(CodexCostEstimate.Calculate(parent, _ => null).Warnings).Reason);
        start.Add(model, counts with { InputTokens = 12 });
        CodexCostEstimate reset = CodexCostEstimate.Calculate(parent, _ => new(1, 1, 1));
        Assert.Null(reset.EstimatedUsd);
        Assert.Equal("invalid_usage", Assert.Single(reset.Warnings).Reason);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0020")]
    public async Task Login_SharesResultsAndFailsLateRequestsAfterEof()
    {
        await using CodexClient client = Client();
        await client.InitializeAsync();
        using CancellationTokenSource cancel = new();
        Task<CodexAccountLoginCompletedEvent> first = client.WaitForLoginCompletionAsync("login", cancel.Token);
        Task<CodexAccountLoginCompletedEvent> second = client.WaitForLoginCompletionAsync("login", default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Notify("account/login/completed", """{"loginId":"login","success":true}""");
        Assert.True((await second.WaitAsync(Timeout)).Success);
        Assert.Same(await second, await client.WaitForLoginCompletionAsync("login", default));
        Task<CodexAccountLoginCompletedEvent> pending = client.WaitForLoginCompletionAsync("next", default);
        _process.Complete();
        await Assert.ThrowsAsync<ChannelClosedException>(() => pending.WaitAsync(Timeout));
        await Assert.ThrowsAsync<ChannelClosedException>(() => client.WaitForLoginCompletionAsync("late", default).WaitAsync(Timeout));
        await Assert.ThrowsAsync<CodexTransportClosedException>(() => client.GetAccountAsync().WaitAsync(Timeout));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-LIFECYCLE-0300")]
    public async Task AppServer_EofDoesNotManufactureATerminalResult()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        _process.Complete();
        CodexTurnResult result = await turn.RunToResultAsync().WaitAsync(Timeout);
        Assert.False(result.TerminalEventSeen);
        Assert.Equal(CodexTurnTerminalState.Incomplete, result.TerminalState);
        Assert.Equal("turn.stream.failed", result.TerminalEventType);
        Assert.NotNull(result.Error);
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0021")]
    public async Task Interrupt_CancelsOutstandingToolWithoutSendingALateResult()
    {
        await using CodexClient client = Client();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CodexFunctionTool tool = new("lookup", "Read value", Json("""{"type":"object"}"""), async (_, token) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                return "unused";
            }
            finally
            {
                cancelled.SetResult();
            }
        });
        CodexThread thread = await client.StartThreadAsync(new() { Tools = [tool] });
        CodexTurn turn = await thread.StartTurnAsync("test");
        JsonObject request = TestJson.Message("item/tool/call",
            Json("""{"threadId":"t","turnId":"a","tool":"lookup","callId":"call","arguments":{}}"""));
        request["id"] = "callback";
        _process.EnqueueStdout(request);
        await started.Task.WaitAsync(Timeout);
        await turn.InterruptAsync().WaitAsync(Timeout);
        await cancelled.Task.WaitAsync(Timeout);
        await client.DisposeAsync();
        Assert.False(_replies.Reader.TryRead(out _));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-0036")]
    public async Task Steering_UsesSubmissionScopedContextAndActiveTurnSettings()
    {
        await using CodexClient client = Client(method => method == "turn/settings/update"
            ? Json("""{"status":"targetUnavailable"}""") : new JsonObject());
        CodexThread thread = await client.StartThreadAsync();
        CodexTurn turn = await thread.StartTurnAsync("prompt", new()
        {
            AdditionalContext = new Dictionary<string, CodexAdditionalContext> { ["ref"] = new("data", "lookup") },
        });
        Assert.True(JsonNode.DeepEquals(Json("""{"ref":{"value":"data","name":"lookup","kind":"untrusted"}}"""),
            Parameters("turn/start")["additionalContext"]));
        await turn.SteerAsync(new CodexSteerRequest([new CodexTextInput { Text = "new" }])
        {
            AdditionalContext = new Dictionary<string, CodexAdditionalContext>(),
            ClientMetadata = new Dictionary<string, string>(),
            ClientMetadataPatch = new Dictionary<string, string> { ["source"] = "editor" },
            ClientUserMessageId = "message",
        });
        JsonObject steer = Parameters("turn/steer");
        Assert.Equal("a", steer["expectedTurnId"]!.ToString());
        Assert.Equal("message", steer["clientUserMessageId"]!.ToString());
        Assert.Empty(steer["additionalContext"]!.AsObject());
        Assert.Empty(steer["responsesapiClientMetadata"]!.AsObject());
        Assert.Equal("editor", steer["responsesapiClientMetadataPatch"]!["source"]!.ToString());
        Assert.False(await turn.UpdateSettingsAsync(new()
        {
            Effort = CodexReasoningEffort.Ultra, ServiceTier = null, Summary = CodexReasoningSummary.Concise,
            ApprovalsReviewer = CodexApprovalsReviewer.User,
        }));
        Assert.True(JsonNode.DeepEquals(Json("""{"threadId":"t","turnId":"a","effort":"ultra","summary":"concise","serviceTier":null,"approvalsReviewer":"user"}"""),
            Parameters("turn/settings/update")));
    }

    [Fact]
    [Trait("Requirement", "REQ-CODEX-SDK-TRANSPORT-0241")]
    public async Task ClientIdentityAndModelChanges_AreNeverReplayedIntoATurn()
    {
        await using CodexClient client = Client();
        CodexTurn turn = await (await client.StartThreadAsync()).StartTurnAsync("test");
        Notify("account/updated", """{"authMode":"chatgpt","reason":"workspaceRoutingReady"}""");
        Notify("account/login/completed", """{"loginId":"id","success":true}""");
        Notify("model/list/changed", """{"modelProvider":"provider"}""");
        Finish();
        List<CodexThreadEvent> events = [];
        await foreach (CodexThreadEvent evt in turn.StreamAsync())
        {
            events.Add(evt);
        }

        Assert.IsType<CodexTurnCompletedEvent>(Assert.Single(events));
        Assert.True((await client.WaitForLoginCompletionAsync("id", default).WaitAsync(Timeout)).Success);
    }
}
