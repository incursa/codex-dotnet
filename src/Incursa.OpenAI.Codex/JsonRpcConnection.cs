using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-TRANSPORT-0247, REQ-CODEX-SDK-TRANSPORT-0248, REQ-CODEX-SDK-CATALOG-0308, REQ-CODEX-SDK-HELPERS-0314, REQ-CODEX-SDK-HELPERS-0318, REQ-CODEX-SDK-HELPERS-0319.

internal sealed class JsonRpcConnection : IAsyncDisposable
{
    private readonly ICodexProcess _process;
    private readonly Func<string, JsonObject?, JsonObject?> _approvalHandler;
    private readonly bool _preserveApprovalOrder;
    private readonly Func<string, string, JsonObject?, CancellationToken, ValueTask<JsonObject?>>? _asyncApprovalHandler;
    private readonly ConcurrentDictionary<string, Action<JsonNode?>> _bindings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (JsonObject? Request, CancellationTokenSource Source)> _callbacks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _activeApprovalRequests = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pendingRequests = new(StringComparer.Ordinal);
    private readonly Channel<JsonObject> _notificationChannel = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = true,
        AllowSynchronousContinuations = false,
    });
    private readonly List<string> _stderrLines = new();
    private readonly object _startGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private volatile Exception? _readerFailure;
    private bool _disposed;
    private bool _started;

    public JsonRpcConnection(
        ICodexProcess process,
        Func<string, JsonObject?, JsonObject?> approvalHandler,
        Func<string, string, JsonObject?, CancellationToken, ValueTask<JsonObject?>>? asyncApprovalHandler = null, bool preserveApprovalOrder = false)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _approvalHandler = approvalHandler ?? throw new ArgumentNullException(nameof(approvalHandler));
        _asyncApprovalHandler = asyncApprovalHandler;
        _preserveApprovalOrder = preserveApprovalOrder;
    }

    public Task InitializeStderrDrainAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        EnsureStarted();
        return Task.CompletedTask;
    }

    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken, Action<JsonNode?>? bind = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        EnsureStarted();

        string id = Guid.NewGuid().ToString("N");
        TaskCompletionSource<JsonNode?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingRequests.TryAdd(id, completion))
        {
            throw new InvalidOperationException($"A pending request already exists for id '{id}'.");
        }

        if (bind is not null)
        {
            _bindings[id] = bind;
        }

        using CancellationTokenRegistration cancellationRegistration = cancellationToken.Register(() =>
            CancelPendingRequest(id, completion, cancellationToken));

        try
        {
            // Check after registering so EOF cannot fall between the check and registration.
            if (_readerFailure is { } failure)
            {
                throw failure;
            }

            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                WriteMessage(new JsonObject
                {
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = parameters ?? new JsonObject(),
                });
            }
            finally
            {
                _writeGate.Release();
            }

            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _bindings.TryRemove(id, out _);
            _pendingRequests.TryRemove(id, out _);
        }
    }

    public async Task NotifyAsync(string method, JsonObject? parameters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        EnsureStarted();

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteMessage(new JsonObject
            {
                ["method"] = method,
                ["params"] = parameters ?? new JsonObject(),
            });
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<JsonObject> NextNotificationAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        EnsureStarted();

        return await _notificationChannel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    public string GetStderrTail(int limit = 40)
    {
        lock (_stderrLines)
        {
            int start = Math.Max(0, _stderrLines.Count - limit);
            return string.Join(Environment.NewLine, _stderrLines.Skip(start));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        FailPendingRequests(new CodexTransportClosedException());
        _notificationChannel.Writer.TryComplete(new CodexTransportClosedException());

        try
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The process already closed its pipe.
            }
            await _process.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await WaitForBackgroundTasksAsync().ConfigureAwait(false);
            await WaitForApprovalTasksAsync().ConfigureAwait(false);
            _writeGate.Dispose();
            _shutdown.Dispose();
        }
    }

    private void EnsureStarted()
    {
        if (_started)
        {
            return;
        }

        lock (_startGate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _stderrTask = DrainStderrAsync(_shutdown.Token);
            _stdoutTask = ReadLoopAsync(_shutdown.Token);
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                string? line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    // The two pipes can signal EOF in either order. Give pending diagnostics
                    // a chance to drain without blocking if the child leaves stderr open.
                    if (_stderrTask is { IsCompleted: false } drain)
                    {
                        await Task.WhenAny(drain, Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken)).ConfigureAwait(false);
                    }

                    throw new CodexTransportClosedException($"The Codex app-server closed stdout. stderr_tail={GetStderrTail()}");
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                JsonObject message = ParseMessage(line);
                if (TryGetServerRequest(message, out string requestId, out string method, out JsonObject? parameters))
                {
                    if (_asyncApprovalHandler is null || (_preserveApprovalOrder && method is not ("item/tool/call" or "item/tool/requestUserInput" or "mcpServer/elicitation/request")))
                    {
                        // Preserve the ordering contract of the source-compatible synchronous
                        // handler. Only the new asynchronous contract is detached from stdout.
                        await HandleServerRequestAsync(requestId, method, parameters).ConfigureAwait(false);
                    }
                    else
                    {
                        StartAsyncApprovalRequest(requestId, method, parameters);
                    }

                    continue;
                }

                if (TryHandleResponse(message))
                {
                    continue;
                }

                if (IsNotification(message))
                {
                    if (message["params"] is JsonObject payload)
                    {
                        if (message["method"]?.ToString() == "serverRequest/resolved" && payload["requestId"] is { } id
                            && _callbacks.TryGetValue(id.ToJsonString(), out var resolved))
                        {
                            CancelCallback(resolved.Source);
                        }
                        if (message["method"]?.ToString() is "turn/completed" or "turn/failed"
                            && payload["threadId"] is { } thread && payload["turn"] is JsonObject turn && turn["id"] is { } turnId)
                        {
                            CancelCallbacks(thread.ToString(), turnId.ToString());
                        }
                    }
                    _notificationChannel.Writer.TryWrite(message);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _readerFailure = exception;
            FailPendingRequests(exception);
            _notificationChannel.Writer.TryComplete(exception);
            return;
        }
        finally
        {
            _shutdown.Cancel();
            _notificationChannel.Writer.TryComplete();
        }
    }

    private async Task DrainStderrAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                string? line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                lock (_stderrLines)
                {
                    _stderrLines.Add(line);
                    if (_stderrLines.Count > 400)
                    {
                        _stderrLines.RemoveAt(0);
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            lock (_stderrLines)
            {
                _stderrLines.Add($"[stderr reader failed] {exception.Message}");
            }
        }
    }

    private async Task WaitForBackgroundTasksAsync()
    {
        Task? stdoutTask = _stdoutTask;
        Task? stderrTask = _stderrTask;

        if (stdoutTask is not null)
        {
            try
            {
                await stdoutTask.ConfigureAwait(false);
            }
            catch
            {
                // Best-effort shutdown: the reader may terminate because the process exited.
            }
        }

        if (stderrTask is not null)
        {
            try
            {
                await stderrTask.ConfigureAwait(false);
            }
            catch
            {
                // Best-effort shutdown: the reader may terminate because the process exited.
            }
        }
    }

    private async Task WaitForApprovalTasksAsync()
    {
        Task[] approvalTasks = _activeApprovalRequests.Values
            .Select(static completion => completion.Task)
            .ToArray();
        if (approvalTasks.Length == 0)
        {
            return;
        }

        Task allApprovals = Task.WhenAll(approvalTasks);
        await Task.WhenAny(allApprovals, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
    }

    internal void CancelCallbacks(string threadId, string turnId)
    {
        foreach (var callback in _callbacks.Values)
        {
            if (callback.Request?["threadId"]?.ToString() == threadId && callback.Request?["turnId"]?.ToString() == turnId)
            {
                CancelCallback(callback.Source);
            }
        }
    }

    private static void CancelCallback(CancellationTokenSource source)
    {
        try
        {
            _ = source.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // The response completed concurrently.
        }
    }

    private void StartAsyncApprovalRequest(string requestId, string method, JsonObject? parameters)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_activeApprovalRequests.TryAdd(requestId, completion))
        {
            return;
        }

        _callbacks[requestId] = (parameters, CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token));
        _ = DispatchAsync();

        async Task DispatchAsync()
        {
            try
            {
                // Reserve function calls in arrival order before moving execution off the reader.
                if (method != "item/tool/call")
                {
                    await Task.Yield();
                }

                await HandleServerRequestAsync(requestId, method, parameters).ConfigureAwait(false);
            }
            finally
            {
                completion.TrySetResult();
            }
        }
    }

    private async Task WriteMessageAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteMessage(message);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void WriteMessage(JsonObject message)
    {
        if (_process.StandardInput is null)
        {
            throw new CodexTransportClosedException();
        }

        _process.StandardInput.WriteLine(message.ToJsonString());
        _process.StandardInput.Flush();
    }

    private async Task HandleServerRequestAsync(string requestId, string method, JsonObject? parameters)
    {
        CancellationToken shutdownToken = _callbacks.TryGetValue(requestId, out var callback) ? callback.Source.Token : _shutdown.Token;
        try
        {
            JsonObject? response;
            try
            {
                response = _asyncApprovalHandler is not null
                    ? await _asyncApprovalHandler(JsonNode.Parse(requestId)!.ToString(), method, parameters, shutdownToken).ConfigureAwait(false)
                    : _approvalHandler(method, parameters);
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
            {
                // Shutdown must not turn an interrupted approval into an approval response.
                return;
            }
            catch (Exception exception)
            {
                // An approval callback failure is fail-closed. The response is deliberately a
                // decline decision instead of accepting the operation or terminating stdout
                // processing for unrelated responses and notifications.
                response = new JsonObject { ["decision"] = "decline" };
                lock (_stderrLines)
                {
                    _stderrLines.Add($"[approval handler failed] {exception.Message}");
                }
            }

            if (shutdownToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await WriteMessageAsync(new JsonObject
                {
                    ["id"] = JsonNode.Parse(requestId),
                    ["result"] = response ?? new JsonObject(),
                }, shutdownToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
            {
                // The transport is shutting down; no late response should be emitted.
            }
            catch (Exception writeException)
            {
                lock (_stderrLines)
                {
                    _stderrLines.Add($"[approval response failed] {writeException.Message}");
                }
            }
        }
        finally
        {
            if (_callbacks.TryRemove(requestId, out var finished))
            {
                finished.Source.Dispose();
            }

            _activeApprovalRequests.TryRemove(requestId, out _);
        }
    }

    private bool TryGetServerRequest(JsonObject message, out string requestId, out string method, out JsonObject? parameters)
    {
        requestId = string.Empty;
        method = string.Empty;
        parameters = null;

        if (!message.TryGetPropertyValue("method", out JsonNode? methodNode) || methodNode is not JsonValue methodValue)
        {
            return false;
        }

        if (!message.TryGetPropertyValue("id", out JsonNode? idNode) || idNode is null)
        {
            return false;
        }

        requestId = idNode.ToJsonString();
        method = methodValue.GetValue<string>() ?? string.Empty;
        parameters = message.TryGetPropertyValue("params", out JsonNode? paramsNode) && paramsNode is JsonObject paramsObject
            ? paramsObject
            : null;
        return true;
    }

    private bool TryHandleResponse(JsonObject message)
    {
        if (!message.TryGetPropertyValue("id", out JsonNode? responseIdNode) || responseIdNode is null)
        {
            return false;
        }

        if (message.TryGetPropertyValue("method", out _))
        {
            return false;
        }

        string responseId = responseIdNode.GetValue<string>();
        if (!_pendingRequests.TryRemove(responseId, out TaskCompletionSource<JsonNode?>? completion))
        {
            return false;
        }

        if (message.TryGetPropertyValue("error", out JsonNode? errorNode) && errorNode is not null)
        {
            completion.TrySetException(errorNode is JsonObject error
                ? CodexRetryPolicy.MapJsonRpcError(error)
                : new CodexInvalidRequestException("Malformed JSON-RPC error response."));
            return true;
        }

        JsonNode? result = message.TryGetPropertyValue("result", out JsonNode? resultNode) ? resultNode : null;
        try
        {
            if (_bindings.TryRemove(responseId, out Action<JsonNode?>? bind))
            {
                bind(result);
            }

            completion.TrySetResult(result);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        return true;
    }

    private void FailPendingRequests(Exception exception)
    {
        foreach (KeyValuePair<string, TaskCompletionSource<JsonNode?>> pair in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(pair.Key, out TaskCompletionSource<JsonNode?>? completion))
            {
                completion.TrySetException(exception);
            }
        }
    }

    private void CancelPendingRequest(string id, TaskCompletionSource<JsonNode?> completion, CancellationToken cancellationToken)
    {
        if (_pendingRequests.TryRemove(id, out TaskCompletionSource<JsonNode?>? pending))
        {
            pending.TrySetCanceled(cancellationToken);
        }
        else
        {
            completion.TrySetCanceled(cancellationToken);
        }
    }

    private static JsonObject ParseMessage(string line)
    {
        JsonNode? node = JsonNode.Parse(line);
        if (node is not JsonObject message)
        {
            throw new CodexInvalidRequestException("Malformed JSON-RPC message.");
        }

        return message;
    }

    private static bool IsNotification(JsonObject message)
        => message.TryGetPropertyValue("method", out _) && !message.ContainsKey("id");

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new CodexTransportClosedException();
        }
    }
}


