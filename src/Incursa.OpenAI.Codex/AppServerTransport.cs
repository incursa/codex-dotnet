using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-CATALOG-0302, REQ-CODEX-SDK-CATALOG-0303, REQ-CODEX-SDK-CATALOG-0304, REQ-CODEX-SDK-HELPERS-0318, REQ-CODEX-SDK-HELPERS-0319.

internal sealed partial class CodexAppServerTransport : ICodexTransport
{
    private static readonly CodexRuntimeCapabilities SupportedCapabilities = new()
    {
        BackendSelection = CodexBackendSelection.AppServer,
        SupportsDeleteThread = true,
        SupportsListThreadTurns = true,
        SupportsUpdateThreadReadState = true,
        SupportsTurnModelSwitching = true,
        SupportsThreadContext = true,
        SupportsFunctionTools = true,
        SupportsMcpServerStatus = true,
        SupportsStartThread = true,
        SupportsResumeThread = true,
        SupportsThreadStreaming = true,
        SupportsTurnSteering = true,
        SupportsTurnInterruption = true,
        SupportsListModels = true,
        SupportsAccountRateLimits = true,
        SupportsAccountLogin = true,
        SupportsAccountRead = true,
        SupportsAccountLogout = true,
        SupportsListThreads = true,
        SupportsReadThread = true,
        SupportsForkThread = true,
        SupportsArchiveThread = true,
        SupportsUnarchiveThread = true,
        SupportsSetThreadName = true,
        SupportsCompactThread = true,
        SupportsThreadGoals = true,
        ExperimentalApi = true,
    };

    private readonly CodexClientOptions _options;
    private readonly CodexTurnConsumerGate _turnConsumerGate;
    private readonly CodexBroadcastObservable<CodexThreadEvent> _events = new();
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly object _sessionGate = new();
    private readonly object _loginGate = new();
    private readonly List<CodexTurnSession> _activeSessions = [];
    private readonly Dictionary<string, CodexTurnSession> _sessionsByTurnId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CodexTurnSession> _sessionsByThreadId = new(StringComparer.Ordinal);
    private readonly Dictionary<CodexTurnSession, TurnSessionGroup> _sessionGroups = [];
    private readonly Dictionary<string, TurnSessionGroup> _completedGroupsByTurnId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TurnSessionGroup> _completedGroupsByThreadId = new(StringComparer.Ordinal);
    private readonly List<PendingNotification> _pendingNotifications = [];
    private readonly Dictionary<string, List<TaskCompletionSource<CodexAccountLoginCompletedEvent>>> _loginWaiters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CodexAccountLoginCompletedEvent> _completedLogins = new(StringComparer.Ordinal);
    private int _sessionRegistrationsInFlight;
    private Exception? _loginFailure;
    private Exception? _notificationFailure;
    private JsonRpcConnection? _connection;
    private ICodexProcess? _process;
    private bool _disposed;
    private bool _initialized;
    private CodexRuntimeMetadata? _metadata;
    private Task? _notificationDispatcherTask;

    public CodexAppServerTransport(CodexClientOptions options, CodexTurnConsumerGate turnConsumerGate)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _turnConsumerGate = turnConsumerGate ?? throw new ArgumentNullException(nameof(turnConsumerGate));
        ValidateApprovalHandlers();
    }

    public CodexRuntimeCapabilities Capabilities => SupportedCapabilities;

    public IObservable<CodexThreadEvent> ObserveEventsAsync() => _events;

    public async Task<CodexRuntimeMetadata> InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ValidateApprovalHandlers();

        if (_initialized && _metadata is not null)
        {
            return _metadata;
        }

        await _initializeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_initialized && _metadata is not null)
            {
                return _metadata;
            }

            if (_connection is null)
            {
                _process = await StartProcessAsync(cancellationToken).ConfigureAwait(false);
                _connection = new JsonRpcConnection(
                    _process,
                    HandleApprovalRequest,
                    HandleApprovalRequestAsync, preserveApprovalOrder: _options.AsyncApprovalHandler is null);
                await _connection.InitializeStderrDrainAsync(cancellationToken).ConfigureAwait(false);
            }

            JsonObject initializeResponse = await RequestObjectAsync(
                "initialize",
                CodexProtocol.CreateInitializeRequest(_options),
                cancellationToken).ConfigureAwait(false);

            await _connection.NotifyAsync("initialized", new JsonObject(), cancellationToken).ConfigureAwait(false);
            CodexRuntimeMetadata metadata = CodexProtocol.NormalizeMetadata(ParseRuntimeMetadata(initializeResponse));
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                JsonObject settings = await RequestObjectAsync("config/read", new JsonObject(), cancellationToken).ConfigureAwait(false);
                if (settings["config"]?["cli_auth_credentials_store"]?.ToString() != "ephemeral")
                {
                    throw new CodexInvalidRequestException("The configured API key requires in-memory credential storage.");
                }

                JsonObject login = await RequestObjectAsync("account/login/start",
                    CodexProtocol.BuildApiKeyLoginParams(_options.ApiKey), cancellationToken).ConfigureAwait(false);
                if (GetString(login, "type") != "apiKey")
                {
                    throw new CodexInvalidRequestException("The runtime did not confirm API key authentication.");
                }
            }

            _metadata = metadata;
            EnsureNotificationDispatcherStarted();
            _initialized = true;
            return _metadata;
        }
        catch
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
            RemoveRoleFiles();
            throw;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task<CodexThreadHandleState> StartThreadAsync(CodexThreadOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await OpenThreadAsync("thread/start", CodexProtocol.BuildThreadStartParams(options), options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadHandleState> ResumeThreadAsync(string threadId, CodexThreadOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await OpenThreadAsync("thread/resume", CodexProtocol.BuildThreadResumeParams(threadId, options), options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadHandleState> ForkThreadAsync(string threadId, CodexThreadForkOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await OpenThreadAsync("thread/fork", CodexProtocol.BuildThreadForkParams(threadId, options), options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadListResult> ListThreadsAsync(CodexThreadListOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonNode? payload = await RequestAsync("thread/list", CodexProtocol.BuildThreadListParams(options), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadListResult(payload);
    }

    public async Task<CodexThreadSnapshot> ReadThreadAsync(string threadId, CodexThreadReadOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/read", CodexProtocol.BuildThreadReadParams(threadId, options), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadSnapshot(GetRequiredObject(payload, "thread")) with
        {
            ReadState = payload["readState"] is JsonObject state ? CodexProtocol.ParseReadState(state) : null,
        };
    }

    public async Task ArchiveThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await RequestAsync("thread/archive", CodexProtocol.BuildThreadArchiveParams(threadId), cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadHandleState> UnarchiveThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/unarchive", CodexProtocol.BuildThreadUnarchiveParams(threadId), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadHandleState(payload, defaults: null);
    }

    public async Task<CodexModelListResult> ListModelsAsync(CodexModelListOptions? options, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonNode? payload = await RequestAsync("model/list", CodexProtocol.BuildModelListParams(options), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseModelListResult(payload);
    }

    public async Task<CodexAccountRateLimitsResult> GetAccountRateLimitsAsync(CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/rateLimits/read", new JsonObject(), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseAccountRateLimitsResult(payload);
    }

    public async Task<CodexLoginResult> LoginWithApiKeyAsync(string apiKey, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/login/start", CodexProtocol.BuildApiKeyLoginParams(apiKey), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseLoginResult(payload);
    }

    public async Task<CodexLoginResult> LoginWithChatGptAuthTokensAsync(
        string accessToken,
        string chatGptAccountId,
        string? chatGptPlanType,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync(
            "account/login/start",
            CodexProtocol.BuildChatGptAuthTokensLoginParams(accessToken, chatGptAccountId, chatGptPlanType),
            cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseLoginResult(payload);
    }

    public async Task<CodexChatGptLoginResult> StartChatGptLoginAsync(bool? codexStreamlinedLogin, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/login/start", CodexProtocol.BuildChatGptLoginParams(codexStreamlinedLogin), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseLoginResult(payload) as CodexChatGptLoginResult
            ?? throw new CodexInvalidRequestException("account/login/start response must be a ChatGPT login result.");
    }

    public async Task<CodexChatGptDeviceCodeLoginResult> StartChatGptDeviceCodeLoginAsync(CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/login/start", CodexProtocol.BuildChatGptDeviceCodeLoginParams(), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseLoginResult(payload) as CodexChatGptDeviceCodeLoginResult
            ?? throw new CodexInvalidRequestException("account/login/start response must be a ChatGPT device-code login result.");
    }

    public async Task<CodexAccountLoginCompletedEvent> WaitForLoginCompletionAsync(string loginId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<CodexAccountLoginCompletedEvent> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_loginGate)
        {
            if (_completedLogins.TryGetValue(loginId, out CodexAccountLoginCompletedEvent? completed))
            {
                return completed;
            }

            if (_loginFailure is not null)
            {
                throw _loginFailure;
            }

            if (!_loginWaiters.TryGetValue(loginId, out List<TaskCompletionSource<CodexAccountLoginCompletedEvent>>? waiters))
            {
                waiters = [];
                _loginWaiters[loginId] = waiters;
            }

            waiters.Add(waiter);
        }

        try
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(() => waiter.TrySetCanceled(cancellationToken));
            return await waiter.Task.ConfigureAwait(false);
        }
        finally
        {
            RemoveLoginWaiter(loginId, waiter);
        }
    }

    public async Task<CodexCancelLoginResult> CancelLoginAsync(string loginId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/login/cancel", CodexProtocol.BuildCancelLoginParams(loginId), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseCancelLoginResult(payload);
    }

    public async Task<CodexAccountReadResult> GetAccountAsync(bool refreshToken, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("account/read", CodexProtocol.BuildAccountReadParams(refreshToken), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseAccountReadResult(payload);
    }

    public async Task LogoutAsync(CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await RequestAsync("account/logout", parameters: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadSnapshot> SetThreadNameAsync(string threadId, string name, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/name/set", CodexProtocol.BuildThreadNameParams(threadId, name), cancellationToken).ConfigureAwait(false);
        return payload.TryGetPropertyValue("thread", out JsonNode? threadNode) && threadNode is JsonObject threadObject
            ? CodexProtocol.ParseThreadSnapshot(threadObject)
            : new CodexThreadSnapshot { Id = threadId, Name = name };
    }

    public async Task CompactThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await RequestAsync("thread/compact/start", CodexProtocol.BuildThreadCompactParams(threadId), cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexThreadGoal?> GetThreadGoalAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/goal/get", CodexProtocol.BuildThreadGoalGetParams(threadId), cancellationToken).ConfigureAwait(false);
        return payload.TryGetPropertyValue("goal", out JsonNode? goalNode) && goalNode is JsonObject goalObject
            ? CodexProtocol.ParseThreadGoal(goalObject)
            : null;
    }

    public async Task<CodexThreadGoal> SetThreadGoalAsync(
        string threadId,
        string? objective,
        CodexThreadGoalStatus? status,
        long? tokenBudget,
        bool tokenBudgetSpecified,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync(
            "thread/goal/set",
            CodexProtocol.BuildThreadGoalSetParams(threadId, objective, status, tokenBudget, tokenBudgetSpecified),
            cancellationToken).ConfigureAwait(false);

        CodexThreadGoal goal = CodexProtocol.ParseThreadGoal(GetRequiredObject(payload, "goal"));
        lock (_sessionGate)
        {
            if (goal.Status == CodexThreadGoalStatus.Active)
            {
                _activeGoals.Add(threadId);
            }
            else
            {
                _activeGoals.Remove(threadId);
            }
        }
        return goal;
    }

    public async Task<bool> ClearThreadGoalAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/goal/clear", CodexProtocol.BuildThreadGoalClearParams(threadId), cancellationToken).ConfigureAwait(false);
        lock (_sessionGate)
        {
            _activeGoals.Remove(threadId);
        }

        return payload.TryGetPropertyValue("cleared", out JsonNode? clearedNode)
            && clearedNode is JsonValue clearedValue
            && clearedValue.TryGetValue<bool>(out bool cleared)
            && cleared;
    }

    public async Task<CodexThreadSnapshot> RollbackThreadAsync(string threadId, int numTurns, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/rollback", CodexProtocol.BuildThreadRollbackParams(threadId, numTurns), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadSnapshot(GetRequiredObject(payload, "thread"));
    }

    public async Task<CodexThreadUnsubscribeStatus> UnsubscribeThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/unsubscribe", CodexProtocol.BuildThreadUnsubscribeParams(threadId), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadUnsubscribeStatus(GetString(payload, "status"));
    }

    public async Task<CodexThreadSnapshot> UpdateThreadMetadataAsync(string threadId, CodexGitInfo? gitInfo, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/metadata/update", CodexProtocol.BuildThreadMetadataUpdateParams(threadId, gitInfo), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadSnapshot(GetRequiredObject(payload, "thread"));
    }

    public async Task<CodexThreadSnapshot> UpdateThreadMetadataAsync(
        string threadId,
        CodexThreadMetadataGitInfoUpdate gitInfo,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        JsonObject payload = await RequestObjectAsync("thread/metadata/update", CodexProtocol.BuildThreadMetadataUpdateParams(threadId, gitInfo), cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseThreadSnapshot(GetRequiredObject(payload, "thread"));
    }

    public async Task ShellCommandThreadAsync(string threadId, string command, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await RequestAsync("thread/shellCommand", CodexProtocol.BuildThreadShellCommandParams(threadId, command), cancellationToken).ConfigureAwait(false);
    }

    public async Task<CodexTurnSession> AttachTurnAsync(
        string threadId,
        string turnId,
        CodexThreadOptions? threadOptions,
        CodexTurnAttachOptions? options,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(threadId))
        {
            throw new ArgumentException("Thread id must not be empty.", nameof(threadId));
        }

        if (string.IsNullOrWhiteSpace(turnId))
        {
            throw new ArgumentException("Turn id must not be empty.", nameof(turnId));
        }

        CodexThreadOptions? resumeOptions = options?.ResumeOptions ?? threadOptions;
        BeginSessionRegistration();
        try
        {
            CodexThreadHandleState handle = await ResumeThreadAsync(threadId, resumeOptions, cancellationToken).ConfigureAwait(false);
            CodexTurnRecord? turn = handle.Snapshot.Turns.FirstOrDefault(candidate => string.Equals(candidate.Id, turnId, StringComparison.Ordinal));
            if (turn is null)
            {
                throw new CodexInvalidRequestException($"Turn '{turnId}' was not found on thread '{threadId}'.");
            }

            if (turn.Status is not CodexTurnStatus.InProgress)
            {
                throw new InvalidOperationException($"Turn '{turnId}' on thread '{threadId}' is not active.");
            }

            string resolvedThreadId = string.IsNullOrWhiteSpace(handle.Snapshot.Id) ? threadId : handle.Snapshot.Id;
            CodexTurnSession session = new(
                resolvedThreadId,
                turn.Id,
                [],
                BuildAttachedTurnOptions(handle.Snapshot, resumeOptions),
                async (activeTurnId, steeredInput, request, token) =>
                {
                    await RequestAsync(
                        "turn/steer",
                        CodexProtocol.BuildTurnSteerParams(resolvedThreadId, activeTurnId, steeredInput, request),
                        token).ConfigureAwait(false);
                },
                async (activeTurnId, token) =>
                {
                    await RequestAsync(
                        "turn/interrupt",
                        CodexProtocol.BuildTurnInterruptParams(resolvedThreadId, activeTurnId),
                        token).ConfigureAwait(false);
                    _connection?.CancelCallbacks(resolvedThreadId, activeTurnId);
                },
                // An attached handle has its own event cursor and consumer lease. The
                // transport fans out notifications to all handles for the turn.
                new CodexTurnConsumerGate());

            session.BindThreadId(resolvedThreadId);
            session.BindTurnId(turn.Id);
            session.SeedTurnRecord(turn);
            RegisterTurnSession(session);
            return session;
        }
        finally
        {
            EndSessionRegistration();
        }
    }

    public async Task<CodexTurnSession> StartTurnAsync(
        string? threadId,
        IReadOnlyList<CodexInputItem> input,
        CodexThreadOptions? threadOptions,
        CodexTurnOptions? options,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        lock (_sessionGate)
        {
            if (threadId is not null)
            {
                if (_injecting.Contains(threadId))
                {
                    throw new CodexInvalidRequestException("Context insertion is in progress.");
                }

                _starting[threadId] = _starting.GetValueOrDefault(threadId) + 1;
            }
        }

        BeginSessionRegistration();
        try
        {
            JsonObject payload = await RequestObjectAsync(
                "turn/start",
                CodexProtocol.BuildTurnStartParams(threadId, input, options),
                cancellationToken).ConfigureAwait(false);

            JsonObject turnObject = GetRequiredObject(payload, "turn");
            CodexTurnRecord turn = CodexProtocol.ParseTurnRecord(turnObject);
            string resolvedThreadId = threadId ?? GetString(payload, "threadId") ?? string.Empty;
            CodexTurnSession session = new(
                resolvedThreadId,
                turn.Id,
                input,
                options,
                async (activeTurnId, steeredInput, request, token) =>
                {
                    await RequestAsync(
                        "turn/steer",
                        CodexProtocol.BuildTurnSteerParams(resolvedThreadId, activeTurnId, steeredInput, request),
                        token).ConfigureAwait(false);
                },
                async (activeTurnId, token) =>
                {
                    await RequestAsync(
                        "turn/interrupt",
                        CodexProtocol.BuildTurnInterruptParams(resolvedThreadId, activeTurnId),
                        token).ConfigureAwait(false);
                    _connection?.CancelCallbacks(resolvedThreadId, activeTurnId);
                },
                // Each returned handle owns its consumer lease. A turn/start
                // response may join an already active turn (for example after
                // external tool output), and those handles must stream the
                // same fan-out independently.
                new CodexTurnConsumerGate());

            session.BindThreadId(resolvedThreadId);
            session.BindTurnId(turn.Id);
            RegisterTurnSession(session);
            return session;
        }
        finally
        {
            EndSessionRegistration();
            lock (_sessionGate)
            {
                if (threadId is not null && --_starting[threadId] == 0)
                {
                    _starting.Remove(threadId);
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        await DisposeConnectionAsync().ConfigureAwait(false);
        RemoveRoleFiles();
        _tools.Clear();
        FailLoginWaiters(new CodexTransportClosedException());
        _events.Complete();
    }

    private void EnsureNotificationDispatcherStarted()
    {
        if (_notificationDispatcherTask is not null)
        {
            return;
        }

        lock (_sessionGate)
        {
            _notificationDispatcherTask ??= RunNotificationDispatcherAsync();
        }
    }

    private async Task RunNotificationDispatcherAsync()
    {
        JsonRpcConnection connection = _connection ?? throw new CodexTransportClosedException();

        try
        {
            while (true)
            {
                JsonObject message = await connection.NextNotificationAsync(CancellationToken.None).ConfigureAwait(false);
                CodexThreadEvent evt = CodexProtocol.ParseThreadEvent(message);
                if (evt is CodexAccountLoginCompletedEvent loginCompleted)
                {
                    CompleteLogin(loginCompleted);
                }

                lock (_sessionGate)
                {
                    if (evt is CodexThreadGoalUpdatedEvent goal)
                    {
                        if (goal.Goal.Status == CodexThreadGoalStatus.Active)
                        {
                            _activeGoals.Add(goal.ThreadId);
                        }
                        else
                        {
                            _activeGoals.Remove(goal.ThreadId);
                        }
                    }
                    if (evt is CodexThreadGoalClearedEvent cleared)
                    {
                        _activeGoals.Remove(cleared.ThreadId);
                    }
                }

                if (evt is CodexThreadDeletedEvent deleted)
                {
                    _tools.TryRemove(deleted.ThreadId, out _);
                }

                // Route before publishing. A client observer can start another turn immediately.
                DispatchNotification(evt);
                _events.Publish(evt);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FailActiveSessions(exception);
            FailLoginWaiters(exception);
            _events.Complete(_disposed ? null : exception);
        }
    }

    private void DispatchNotification(CodexThreadEvent evt)
    {
        if (evt is CodexAccountUpdatedEvent or CodexAccountLoginCompletedEvent or CodexModelListChangedEvent)
        {
            return;
        }

        (string? turnId, string? threadId) = GetRoutingIdentifiers(evt);
        bool hasRoutingIdentifier = !string.IsNullOrWhiteSpace(turnId) || !string.IsNullOrWhiteSpace(threadId);

        lock (_sessionGate)
        {
            CodexTurnSession? session = ResolveSessionLocked(turnId, threadId, allowUnkeyedFallback: !hasRoutingIdentifier);
            if (session is null)
            {
                if (_sessionRegistrationsInFlight > 0)
                {
                    _pendingNotifications.Add(new PendingNotification(evt, turnId, threadId));
                }

                return;
            }

            DeliverNotification(session, evt);
        }
    }

    private void BeginSessionRegistration()
    {
        lock (_sessionGate)
        {
            _sessionRegistrationsInFlight++;
        }
    }

    private void EndSessionRegistration()
    {
        lock (_sessionGate)
        {
            if (_sessionRegistrationsInFlight > 0)
            {
                _sessionRegistrationsInFlight--;
            }

            if (_sessionRegistrationsInFlight == 0)
            {
                _pendingNotifications.Clear();
                CleanupCompletedGroupsLocked();
            }
        }
    }

    private void RegisterTurnSession(CodexTurnSession session)
    {
        lock (_sessionGate)
        {
            TurnSessionGroup? group = FindSessionGroupLocked(session);
            if (group is null)
            {
                group = new TurnSessionGroup();
            }

            // Replay the existing group's history into only this newly registered
            // handle. Existing handles already consumed those events.
            foreach (CodexThreadEvent evt in group.Events)
            {
                session.AppendEvent(evt);
            }

            group.Sessions.Add(session);
            _sessionGroups[session] = group;
            if (group.Completed)
            {
                // A terminal notification can race an attach/resume response. Replay
                // the retained history to this handle, then close only this handle.
                session.CompleteWriter();
                return;
            }

            if (!string.IsNullOrWhiteSpace(session.Id) && !_sessionsByTurnId.ContainsKey(session.Id))
            {
                _sessionsByTurnId[session.Id] = session;
            }

            if (!string.IsNullOrWhiteSpace(session.ThreadId) && !_sessionsByThreadId.ContainsKey(session.ThreadId))
            {
                _sessionsByThreadId[session.ThreadId] = session;
            }

            _activeSessions.Add(session);
            DispatchBufferedNotificationsLocked();
            if (_notificationFailure is not null && _activeSessions.Contains(session))
            {
                // EOF can win the race with a successful start/resume response.
                // Replay buffered terminal events first; otherwise close this late
                // handle with the recorded transport failure instead of hanging.
                FailActiveSessions(_notificationFailure);
            }
        }
    }

    private void DispatchBufferedNotificationsLocked()
    {
        while (true)
        {
            PendingNotification? pending = null;
            CodexTurnSession? session = null;

            for (int i = 0; i < _pendingNotifications.Count; i++)
            {
                PendingNotification candidate = _pendingNotifications[i];
                session = ResolveSessionLocked(candidate.TurnId, candidate.ThreadId, allowUnkeyedFallback: string.IsNullOrWhiteSpace(candidate.TurnId) && string.IsNullOrWhiteSpace(candidate.ThreadId));
                if (session is null)
                {
                    continue;
                }

                pending = candidate;
                _pendingNotifications.RemoveAt(i);
                break;
            }

            if (pending is null || session is null)
            {
                return;
            }

            DeliverNotification(session, pending.Event);
        }
    }

    private void DeliverNotification(CodexTurnSession session, CodexThreadEvent evt)
    {
        if (!_sessionGroups.TryGetValue(session, out TurnSessionGroup? group))
        {
            session.AppendEvent(evt);
            ReindexSessionLocked(session);
        }
        else
        {
            group.Events.Add(evt);
            foreach (CodexTurnSession handle in group.Sessions.ToArray())
            {
                handle.AppendEvent(evt);
                ReindexSessionLocked(handle);
            }
        }

        if (evt is CodexTurnCompletedEvent or CodexTurnFailedEvent)
        {
            CompleteAndUnregisterSession(session);
        }
    }

    private void ReindexSessionLocked(CodexTurnSession session)
    {
        RemoveSessionMappingsLocked(_sessionsByTurnId, session, session.Id);
        RemoveSessionMappingsLocked(_sessionsByThreadId, session, session.ThreadId);

        if (!string.IsNullOrWhiteSpace(session.Id) && !_sessionsByTurnId.ContainsKey(session.Id))
        {
            _sessionsByTurnId[session.Id] = session;
        }

        if (!string.IsNullOrWhiteSpace(session.ThreadId) && !_sessionsByThreadId.ContainsKey(session.ThreadId))
        {
            _sessionsByThreadId[session.ThreadId] = session;
        }
    }

    private TurnSessionGroup? FindSessionGroupLocked(CodexTurnSession session)
    {
        // Once the server has supplied an explicit turn id, it is authoritative.
        // Falling back to the thread id can attach a new turn to an older
        // completed group while the start response is still in flight.
        if (!string.IsNullOrWhiteSpace(session.Id))
        {
            if (_sessionsByTurnId.TryGetValue(session.Id, out CodexTurnSession? byTurn)
                && _sessionGroups.TryGetValue(byTurn, out TurnSessionGroup? turnGroup))
            {
                return turnGroup;
            }

            return _completedGroupsByTurnId.TryGetValue(session.Id, out TurnSessionGroup? completedTurnGroup)
                ? completedTurnGroup
                : null;
        }

        if (_sessionsByThreadId.TryGetValue(session.ThreadId, out CodexTurnSession? byThread)
            && _sessionGroups.TryGetValue(byThread, out TurnSessionGroup? threadGroup))
        {
            return threadGroup;
        }

        return _completedGroupsByThreadId.TryGetValue(session.ThreadId, out TurnSessionGroup? completedThreadGroup)
            ? completedThreadGroup
            : null;
    }

    private void CompleteAndUnregisterSession(CodexTurnSession session)
    {
        lock (_sessionGate)
        {
            if (!_sessionGroups.TryGetValue(session, out TurnSessionGroup? group))
            {
                RemoveSessionMappingsLocked(_sessionsByTurnId, session, exceptKey: null);
                RemoveSessionMappingsLocked(_sessionsByThreadId, session, exceptKey: null);
                _activeSessions.Remove(session);
                session.CompleteWriter();
                return;
            }

            if (_sessionRegistrationsInFlight > 0)
            {
                group.Completed = true;
                if (!string.IsNullOrWhiteSpace(session.Id))
                {
                    _completedGroupsByTurnId[session.Id] = group;
                }

                if (!string.IsNullOrWhiteSpace(session.ThreadId))
                {
                    _completedGroupsByThreadId[session.ThreadId] = group;
                }

                foreach (CodexTurnSession handle in group.Sessions.ToArray())
                {
                    RemoveSessionMappingsLocked(_sessionsByTurnId, handle, exceptKey: null);
                    RemoveSessionMappingsLocked(_sessionsByThreadId, handle, exceptKey: null);
                    _activeSessions.Remove(handle);
                    handle.CompleteWriter();
                }

                return;
            }

            foreach (CodexTurnSession handle in group.Sessions.ToArray())
            {
                RemoveSessionMappingsLocked(_sessionsByTurnId, handle, exceptKey: null);
                RemoveSessionMappingsLocked(_sessionsByThreadId, handle, exceptKey: null);
                _activeSessions.Remove(handle);
                _sessionGroups.Remove(handle);
                handle.CompleteWriter();
            }

            group.Sessions.Clear();
            group.Events.Clear();
        }
    }

    private void CleanupCompletedGroupsLocked()
    {
        foreach (TurnSessionGroup group in _completedGroupsByTurnId.Values.Concat(_completedGroupsByThreadId.Values).Distinct())
        {
            foreach (CodexTurnSession handle in group.Sessions)
            {
                _sessionGroups.Remove(handle);
            }

            group.Sessions.Clear();
            group.Events.Clear();
        }

        _completedGroupsByTurnId.Clear();
        _completedGroupsByThreadId.Clear();
    }

    private void CompleteLogin(CodexAccountLoginCompletedEvent evt)
    {
        if (string.IsNullOrWhiteSpace(evt.LoginId))
        {
            return;
        }

        List<TaskCompletionSource<CodexAccountLoginCompletedEvent>> waiters = [];
        lock (_loginGate)
        {
            _completedLogins[evt.LoginId] = evt;
            if (_loginWaiters.Remove(evt.LoginId, out List<TaskCompletionSource<CodexAccountLoginCompletedEvent>>? existing))
            {
                waiters.AddRange(existing);
            }
        }

        foreach (TaskCompletionSource<CodexAccountLoginCompletedEvent> waiter in waiters)
        {
            waiter.TrySetResult(evt);
        }
    }

    private void RemoveLoginWaiter(string loginId, TaskCompletionSource<CodexAccountLoginCompletedEvent> waiter)
    {
        lock (_loginGate)
        {
            if (!_loginWaiters.TryGetValue(loginId, out List<TaskCompletionSource<CodexAccountLoginCompletedEvent>>? waiters))
            {
                return;
            }

            waiters.Remove(waiter);
            if (waiters.Count == 0)
            {
                _loginWaiters.Remove(loginId);
            }
        }
    }

    private static void RemoveSessionMappingsLocked(
        Dictionary<string, CodexTurnSession> sessions,
        CodexTurnSession session,
        string? exceptKey)
    {
        foreach (KeyValuePair<string, CodexTurnSession> pair in sessions.ToArray())
        {
            if (ReferenceEquals(pair.Value, session)
                && !string.Equals(pair.Key, exceptKey, StringComparison.Ordinal))
            {
                sessions.Remove(pair.Key);
            }
        }
    }

    private void FailActiveSessions(Exception exception)
    {
        List<(CodexTurnSession Representative, IReadOnlyList<CodexTurnSession> Handles)> groups;
        lock (_sessionGate)
        {
            _notificationFailure = exception;
            groups = _activeSessions
                .GroupBy(session => _sessionGroups.TryGetValue(session, out TurnSessionGroup? group) ? group : null)
                .Select(group =>
                {
                    List<CodexTurnSession> handles = group.ToList();
                    return (handles[0], (IReadOnlyList<CodexTurnSession>)handles);
                })
                .ToList();
            _activeSessions.Clear();
            _sessionsByTurnId.Clear();
            _sessionsByThreadId.Clear();
            _sessionGroups.Clear();
            if (_sessionRegistrationsInFlight == 0)
            {
                _pendingNotifications.Clear();
            }
        }

        foreach ((CodexTurnSession session, IReadOnlyList<CodexTurnSession> handles) in groups)
        {
            CodexThreadEvent failedEvent = new CodexTurnFailedEvent
            {
                IsTransportFailure = true,
                ThreadId = session.ThreadId,
                Turn = new CodexTurnRecord
                {
                    Id = session.Id,
                    Status = CodexTurnStatus.Failed,
                    Items = session.Items,
                    Error = new CodexTurnError
                    {
                        Message = exception.Message,
                        AdditionalDetails = exception.InnerException?.Message,
                    },
                },
            };
            _events.Publish(failedEvent);
            foreach (CodexTurnSession handle in handles)
            {
                handle.AppendEvent(failedEvent);
                handle.CompleteWriter();
            }
        }
    }

    private void FailLoginWaiters(Exception exception)
    {
        List<TaskCompletionSource<CodexAccountLoginCompletedEvent>> waiters = [];
        lock (_loginGate)
        {
            _loginFailure = exception;
            foreach (List<TaskCompletionSource<CodexAccountLoginCompletedEvent>> loginWaiters in _loginWaiters.Values)
            {
                waiters.AddRange(loginWaiters);
            }

            _loginWaiters.Clear();
        }

        foreach (TaskCompletionSource<CodexAccountLoginCompletedEvent> waiter in waiters)
        {
            waiter.TrySetException(exception);
        }
    }

    private CodexRuntimeMetadata ParseRuntimeMetadata(JsonObject response)
    {
        CodexServerInfo? serverInfo = null;
        if (response.TryGetPropertyValue("serverInfo", out JsonNode? serverNode) && serverNode is JsonObject serverObject)
        {
            serverInfo = new CodexServerInfo
            {
                Name = GetString(serverObject, "name"),
                Version = GetString(serverObject, "version"),
            };
        }

        return new CodexRuntimeMetadata
        {
            ServerInfo = serverInfo,
            UserAgent = GetString(response, "userAgent"),
            PlatformFamily = GetString(response, "platformFamily"),
            PlatformOs = GetString(response, "platformOs"),
        };
    }

    private async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken, Action<JsonNode?>? bind = null)
    {
        if (_connection is null)
        {
            throw new CodexTransportClosedException();
        }

        JsonRpcConnection connection = _connection;
        return await CodexRetryPolicy.RetryOnOverloadAsync(
            token => connection.RequestAsync(method, parameters?.DeepClone().AsObject(), token, bind),
            cancellationToken: cancellationToken, queueOnly: true).ConfigureAwait(false);
    }

    private async Task<JsonObject> RequestObjectAsync(string method, JsonObject parameters, CancellationToken cancellationToken, Action<JsonNode?>? bind = null)
    {
        JsonNode? payload = await RequestAsync(method, parameters, cancellationToken, bind).ConfigureAwait(false);
        if (payload is not JsonObject obj)
        {
            throw new CodexInvalidRequestException($"{method} response must be a JSON object.");
        }

        return obj;
    }

    private async Task<CodexRuntimeMetadata> EnsureInitializedAsync(CancellationToken cancellationToken)
        => await InitializeAsync(cancellationToken).ConfigureAwait(false);

    private async Task<ICodexProcess> StartProcessAsync(CancellationToken cancellationToken)
    {
        string executablePath = CodexExecutableResolver.Resolve(_options);
        List<string> args = BuildLaunchArguments();
        await AddRoleOverridesAsync(args, cancellationToken).ConfigureAwait(false);
        args.Add("app-server");
        args.Add("--listen");
        args.Add("stdio://");
        ICodexProcessLauncher launcher = _options.ProcessLauncher ?? new ProcessCodexProcessLauncher();
        return await launcher.StartAsync(
            new CodexProcessStartInfo(
                executablePath,
                args,
                WorkingDirectory: null,
                CodexExecutableResolver.BuildEnvironment(_options)),
            cancellationToken).ConfigureAwait(false);
    }

    private List<string> BuildLaunchArguments()
    {
        List<string> args = [];
        foreach (string overrideValue in CodexConfigSerialization.FlattenConfigOverrides(_options.Config))
        {
            args.Add("--config");
            args.Add(overrideValue);
        }

        if (_options.RawConfigOverrides is { Count: > 0 })
        {
            foreach (string overrideValue in _options.RawConfigOverrides)
            {
                args.Add("--config");
                args.Add(overrideValue);
            }
        }

        foreach (string overrideValue in CodexConfigSerialization.FlattenPlanModeOverrides(_options.PlanMode))
        {
            args.Add("--config");
            args.Add(overrideValue);
        }

        if (!string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            args.Add("--config");
            args.Add($"openai_base_url={System.Text.Json.JsonSerializer.Serialize(_options.BaseUrl)}");
        }
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            args.Add("--config");
            args.Add("cli_auth_credentials_store=\"ephemeral\"");
        }
        return args;
    }

    private JsonObject HandleApprovalRequest(string method, JsonObject? request)
    {
        if (_options.ApprovalHandler is not null)
        {
            JsonObject? handled = _options.ApprovalHandler(method, request);
            return handled ?? new JsonObject();
        }

        return CreateApprovalResponse(CodexApprovalDecision.Decline);
    }

    private async ValueTask<JsonObject?> HandleApprovalRequestAsync(
        string requestId,
        string method,
        JsonObject? request,
        CancellationToken cancellationToken)
    {
        if (method is "item/tool/call" or "item/tool/requestUserInput" or "mcpServer/elicitation/request")
        {
            return await HandleToolRequestAsync(method, request, cancellationToken).ConfigureAwait(false);
        }

        if (_options.AsyncApprovalHandler is not null)
        {
            CodexApprovalDecision decision = await _options.AsyncApprovalHandler(
                new CodexApprovalRequest(requestId, method, request),
                cancellationToken).ConfigureAwait(false);
            return CreateApprovalResponse(decision);
        }

        return HandleApprovalRequest(method, request);
    }

    private void ValidateApprovalHandlers()
    {
        if (_options.ApprovalHandler is not null && _options.AsyncApprovalHandler is not null)
        {
            throw new ArgumentException(
                "Configure either ApprovalHandler or AsyncApprovalHandler, not both.",
                nameof(_options));
        }
    }

    private static JsonObject CreateApprovalResponse(CodexApprovalDecision decision)
        => new()
        {
            ["decision"] = decision switch
            {
                CodexApprovalDecision.Accept => "accept",
                CodexApprovalDecision.AcceptForSession => "acceptForSession",
                CodexApprovalDecision.Cancel => "cancel",
                _ => "decline",
            },
        };

    private async Task DisposeConnectionAsync()
    {
        if (_connection is not null)
        {
            try
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort shutdown.
            }
            finally
            {
                _connection = null;
                _process = null;
            }
        }
        else if (_process is not null)
        {
            try
            {
                await _process.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort shutdown.
            }
            finally
            {
                _process = null;
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new CodexTransportClosedException();
        }
    }

    private static JsonObject GetRequiredObject(JsonObject payload, string name)
    {
        if (payload.TryGetPropertyValue(name, out JsonNode? node) && node is JsonObject obj)
        {
            return obj;
        }

        throw new CodexInvalidRequestException($"Expected '{name}' to be a JSON object.");
    }

    private static string? GetString(JsonObject? payload, string name)
        => payload is not null && payload.TryGetPropertyValue(name, out JsonNode? node) ? node?.GetValue<string>() : null;

    private static CodexTurnOptions BuildAttachedTurnOptions(CodexThreadSnapshot snapshot, CodexThreadOptions? threadOptions)
        => new()
        {
            ApprovalPolicy = threadOptions?.ApprovalPolicy,
            ApprovalsReviewer = threadOptions?.ApprovalsReviewer,
            Effort = threadOptions?.ModelReasoningEffort,
            Model = threadOptions?.Model,
            Personality = threadOptions?.Personality,
            SandboxPolicy = threadOptions?.Sandbox,
            ServiceTier = threadOptions?.ServiceTier,
            WorkingDirectory = string.IsNullOrWhiteSpace(snapshot.Cwd) ? threadOptions?.WorkingDirectory : snapshot.Cwd,
        };

    private static (string? TurnId, string? ThreadId) GetRoutingIdentifiers(CodexThreadEvent evt)
    {
        return evt switch
        {
            CodexTurnStartedEvent turnStarted => (turnStarted.Turn.Id, turnStarted.ThreadId),
            CodexTurnCompletedEvent turnCompleted => (turnCompleted.Turn.Id, turnCompleted.ThreadId),
            CodexTurnFailedEvent turnFailed => (turnFailed.Turn.Id, turnFailed.ThreadId),
            CodexItemStartedEvent itemStarted => (itemStarted.TurnId, itemStarted.ThreadId),
            CodexItemUpdatedEvent itemUpdated => (itemUpdated.TurnId, itemUpdated.ThreadId),
            CodexItemCompletedEvent itemCompleted => (itemCompleted.TurnId, itemCompleted.ThreadId),
            CodexItemAutoApprovalReviewStartedEvent autoApprovalStarted => (autoApprovalStarted.TurnId, autoApprovalStarted.ThreadId),
            CodexItemAutoApprovalReviewCompletedEvent autoApprovalCompleted => (autoApprovalCompleted.TurnId, autoApprovalCompleted.ThreadId),
            CodexThreadErrorEvent threadError => (threadError.TurnId, threadError.ThreadId),
            CodexThreadStartedEvent threadStarted => (null, threadStarted.Thread.Id),
            CodexHookStartedEvent hookStarted => (hookStarted.TurnId, hookStarted.ThreadId),
            CodexHookCompletedEvent hookCompleted => (hookCompleted.TurnId, hookCompleted.ThreadId),
            CodexWarningEvent warning => (null, warning.ThreadId),
            CodexGuardianWarningEvent guardianWarning => (null, guardianWarning.ThreadId),
            CodexServerRequestResolvedEvent serverRequestResolved => (null, serverRequestResolved.ThreadId),
            CodexThreadGoalUpdatedEvent goalUpdated => (goalUpdated.TurnId, goalUpdated.ThreadId),
            CodexThreadGoalClearedEvent goalCleared => (null, goalCleared.ThreadId),
            CodexThreadStatusChangedEvent statusChanged => (null, statusChanged.ThreadId),
            CodexThreadDeletedEvent deleted => (null, deleted.ThreadId),
            CodexThreadSectionChangedEvent section => (null, section.ThreadId),
            CodexThreadReadStateChangedEvent read => (null, read.ThreadId),
            CodexMcpServerStartupStatusUpdatedEvent startup => (null, startup.ThreadId),
            CodexThreadArchivedEvent archived => (null, archived.ThreadId),
            CodexThreadClosedEvent closed => (null, closed.ThreadId),
            CodexThreadCompactedEvent compacted => (compacted.TurnId, compacted.ThreadId),
            CodexThreadNameUpdatedEvent nameUpdated => (null, nameUpdated.ThreadId),
            CodexThreadTokenUsageUpdatedEvent tokenUsageUpdated => (tokenUsageUpdated.TurnId, tokenUsageUpdated.ThreadId),
            CodexThreadUnarchivedEvent unarchived => (null, unarchived.ThreadId),
            CodexThreadSettingsUpdatedEvent settingsUpdated => (null, settingsUpdated.ThreadId),
            CodexTurnDiffUpdatedEvent diffUpdated => (diffUpdated.TurnId, diffUpdated.ThreadId),
            CodexTurnPlanUpdatedEvent planUpdated => (planUpdated.TurnId, planUpdated.ThreadId),
            CodexPlanDeltaEvent planDelta => (planDelta.TurnId, planDelta.ThreadId),
            CodexAgentMessageDeltaEvent agentMessageDelta => (agentMessageDelta.TurnId, agentMessageDelta.ThreadId),
            CodexCommandExecutionOutputDeltaEvent commandExecutionDelta => (commandExecutionDelta.TurnId, commandExecutionDelta.ThreadId),
            CodexCommandExecutionTerminalInteractionEvent terminalInteraction => (terminalInteraction.TurnId, terminalInteraction.ThreadId),
            CodexFileChangeOutputDeltaEvent fileChangeOutputDelta => (fileChangeOutputDelta.TurnId, fileChangeOutputDelta.ThreadId),
            CodexFileChangePatchUpdatedEvent fileChangePatchUpdated => (fileChangePatchUpdated.TurnId, fileChangePatchUpdated.ThreadId),
            CodexMcpToolCallProgressEvent mcpToolCallProgress => (mcpToolCallProgress.TurnId, mcpToolCallProgress.ThreadId),
            CodexReasoningTextDeltaEvent reasoningTextDelta => (reasoningTextDelta.TurnId, reasoningTextDelta.ThreadId),
            CodexReasoningSummaryPartAddedEvent reasoningSummaryPartAdded => (reasoningSummaryPartAdded.TurnId, reasoningSummaryPartAdded.ThreadId),
            CodexReasoningSummaryTextDeltaEvent reasoningSummaryTextDelta => (reasoningSummaryTextDelta.TurnId, reasoningSummaryTextDelta.ThreadId),
            CodexAuthRecoveryEvent recovery => (recovery.TurnId, recovery.ThreadId),
            CodexModelSafetyBufferingUpdatedEvent buffering => (buffering.TurnId, buffering.ThreadId),
            CodexModelReroutedEvent modelRerouted => (modelRerouted.TurnId, modelRerouted.ThreadId),
            CodexModelVerificationEvent modelVerification => (modelVerification.TurnId, modelVerification.ThreadId),
            CodexThreadRealtimeStartedEvent realtimeStarted => (null, realtimeStarted.ThreadId),
            CodexThreadRealtimeItemAddedEvent realtimeItemAdded => (null, realtimeItemAdded.ThreadId),
            CodexThreadRealtimeTranscriptDeltaEvent realtimeTranscriptDelta => (null, realtimeTranscriptDelta.ThreadId),
            CodexThreadRealtimeTranscriptDoneEvent realtimeTranscriptDone => (null, realtimeTranscriptDone.ThreadId),
            CodexThreadRealtimeOutputAudioDeltaEvent realtimeOutputAudioDelta => (null, realtimeOutputAudioDelta.ThreadId),
            CodexThreadRealtimeSdpEvent realtimeSdp => (null, realtimeSdp.ThreadId),
            CodexThreadRealtimeErrorEvent realtimeError => (null, realtimeError.ThreadId),
            CodexThreadRealtimeClosedEvent realtimeClosed => (null, realtimeClosed.ThreadId),
            CodexRawResponseItemCompletedEvent rawResponseItemCompleted => (rawResponseItemCompleted.TurnId, rawResponseItemCompleted.ThreadId),
            CodexUnknownThreadEvent unknown => (GetString(unknown.RawPayload, "turnId"), GetString(unknown.RawPayload, "threadId")),
            _ => (null, null),
        };
    }

    private CodexTurnSession? ResolveSessionLocked(string? turnId, string? threadId, bool allowUnkeyedFallback)
    {
        if (!string.IsNullOrWhiteSpace(turnId))
        {
            // A control request may have rebound a handle after an active-turn mismatch.
            if (!_sessionsByTurnId.TryGetValue(turnId, out CodexTurnSession? byTurn) || byTurn.Id != turnId)
            {
                byTurn = _activeSessions.FirstOrDefault(session => session.Id == turnId);
            }

            return byTurn is not null && (string.IsNullOrWhiteSpace(threadId) || threadId == byTurn.ThreadId) ? byTurn : null;
        }

        if (!string.IsNullOrWhiteSpace(threadId) && _sessionsByThreadId.TryGetValue(threadId, out CodexTurnSession? byThread))
        {
            return byThread;
        }

        if (allowUnkeyedFallback && _activeSessions.Count > 0)
        {
            return _activeSessions[^1];
        }

        return null;
    }

    private sealed record PendingNotification(CodexThreadEvent Event, string? TurnId, string? ThreadId);

    private sealed class TurnSessionGroup
    {
        public List<CodexTurnSession> Sessions { get; } = [];

        public List<CodexThreadEvent> Events { get; } = [];

        public bool Completed { get; set; }
    }
}
