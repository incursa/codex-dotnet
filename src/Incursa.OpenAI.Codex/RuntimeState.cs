using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Incursa.OpenAI.Codex;

internal sealed class CodexTurnSession
{
    private readonly object _gate = new();
    private readonly List<CodexInputItem> _steeredInput = new();
    private readonly List<CodexThreadItem> _items = new();
    private readonly CodexTurnConsumerGate? _consumerGate;
    private readonly Func<string, IReadOnlyList<CodexInputItem>, CodexSteerRequest?, CancellationToken, Task> _steerHandler;
    private readonly Func<string, CancellationToken, Task> _interruptHandler;
    private bool _consumerClaimed;
    private bool _interruptRequested;
    private string _threadId;
    private Action<string>? _onThreadId;
    private string _id;
    private CodexTurnStatus _status = CodexTurnStatus.InProgress;
    private CodexTurnError? _error;
    private CodexUsage? _usage;
    private string? _source;

    public CodexTurnSession(
        string threadId,
        string turnId,
        IReadOnlyList<CodexInputItem> input,
        CodexTurnOptions? options,
        Func<string, IReadOnlyList<CodexInputItem>, CancellationToken, Task> steerHandler,
        Func<string, CancellationToken, Task> interruptHandler,
        CodexTurnConsumerGate? consumerGate = null)
        : this(threadId, turnId, input, options, (id, items, _, token) => steerHandler(id, items, token), interruptHandler, consumerGate)
    {
    }

    internal CodexTurnSession(
        string threadId,
        string turnId,
        IReadOnlyList<CodexInputItem> input,
        CodexTurnOptions? options,
        Func<string, IReadOnlyList<CodexInputItem>, CodexSteerRequest?, CancellationToken, Task> steerHandler,
        Func<string, CancellationToken, Task> interruptHandler,
        CodexTurnConsumerGate? consumerGate)
    {
        _threadId = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId;
        _id = string.IsNullOrWhiteSpace(turnId) ? string.Empty : turnId;
        Input = input;
        Options = options;
        _source = options?.Source;
        _consumerGate = consumerGate;
        _steerHandler = steerHandler;
        _interruptHandler = interruptHandler;
        Channel = System.Threading.Channels.Channel.CreateUnbounded<CodexThreadEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
            AllowSynchronousContinuations = false,
        });
    }

    public string ThreadId
    {
        get
        {
            lock (_gate)
            {
                return _threadId;
            }
        }
    }

    public string Id
    {
        get
        {
            lock (_gate)
            {
                return _id;
            }
        }
    }

    public IReadOnlyList<CodexInputItem> Input { get; }

    public CodexTurnOptions? Options { get; }

    public Channel<CodexThreadEvent> Channel { get; }

    public ChannelWriter<CodexThreadEvent> Writer => Channel.Writer;

    public bool IsInterruptRequested
    {
        get
        {
            lock (_gate)
            {
                return _interruptRequested;
            }
        }
    }

    public IReadOnlyList<CodexInputItem> SteeredInput
    {
        get
        {
            lock (_gate)
            {
                return _steeredInput.ToArray();
            }
        }
    }

    public IReadOnlyList<CodexThreadItem> Items
    {
        get
        {
            lock (_gate)
            {
                return _items.ToArray();
            }
        }
    }

    public CodexTurnStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public CodexTurnError? Error
    {
        get
        {
            lock (_gate)
            {
                return _error;
            }
        }
    }

    public CodexUsage? Usage
    {
        get
        {
            lock (_gate)
            {
                return _usage;
            }
        }
    }

    public async IAsyncEnumerable<CodexThreadEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        CodexTurnConsumerGate.Lease? globalLease = null;
        if (_consumerGate is not null)
        {
            globalLease = await _consumerGate.AcquireAsync(Id, cancellationToken).ConfigureAwait(false);
        }

        if (!TryBeginConsumer())
        {
            if (globalLease is not null)
            {
                await globalLease.DisposeAsync().ConfigureAwait(false);
            }
            throw new InvalidOperationException($"Turn '{Id}' already has an active consumer.");
        }

        try
        {
            await foreach (CodexThreadEvent evt in Channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            EndConsumer();
            if (globalLease is not null)
            {
                await globalLease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public Task SteerAsync(IReadOnlyList<CodexInputItem> input, CancellationToken cancellationToken)
        => SteerAsync(input, null, cancellationToken);

    internal async Task SteerAsync(IReadOnlyList<CodexInputItem> input, CodexSteerRequest? request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_status is not CodexTurnStatus.InProgress)
            {
                throw new InvalidOperationException($"Turn '{Id}' is no longer active.");
            }
        }

        string turnId = Id;
        try
        {
            await _steerHandler(turnId, input, request, cancellationToken).ConfigureAwait(false);
        }
        catch (CodexJsonRpcException exception) when (TryGetActiveTurnMismatch(exception, turnId, out string activeTurnId))
        {
            BindTurnId(activeTurnId);
            await _steerHandler(activeTurnId, input, request, cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _steeredInput.AddRange(input);
        }
    }

    public async Task InterruptAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_status is not CodexTurnStatus.InProgress)
            {
                throw new InvalidOperationException($"Turn '{Id}' is no longer active.");
            }
        }

        string turnId = Id;
        try
        {
            await _interruptHandler(turnId, cancellationToken).ConfigureAwait(false);
        }
        catch (CodexJsonRpcException exception) when (TryGetActiveTurnMismatch(exception, turnId, out string activeTurnId))
        {
            BindTurnId(activeTurnId);
            await _interruptHandler(activeTurnId, cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _interruptRequested = true;
            _status = CodexTurnStatus.Interrupted;
        }
    }

    public void InterruptFromTransport()
    {
        lock (_gate)
        {
            _interruptRequested = true;
            if (_status is CodexTurnStatus.InProgress)
            {
                _status = CodexTurnStatus.Interrupted;
            }
        }
    }

    // Exec can announce the thread before or after the first turn handle is returned.
    internal void OnThreadIdAvailable(Action<string> bind)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_threadId))
            {
                _onThreadId = bind;
                return;
            }

            bind(_threadId);
        }
    }

    public void AppendEvent(CodexThreadEvent evt)
    {
        lock (_gate)
        {
            switch (evt)
            {
                case CodexThreadStartedEvent started when !string.IsNullOrWhiteSpace(started.Thread.Id):
                    _threadId = started.Thread.Id;
                    break;
                case CodexTurnStartedEvent startedTurn when !string.IsNullOrWhiteSpace(startedTurn.Turn.Id):
                    if (!string.IsNullOrWhiteSpace(startedTurn.ThreadId))
                    {
                        _threadId = startedTurn.ThreadId;
                    }
                    _id = startedTurn.Turn.Id;
                    _status = CodexTurnStatus.InProgress;
                    break;
                case CodexThreadTokenUsageUpdatedEvent usage:
                    _usage = usage.TokenUsage;
                    break;
                case CodexItemCompletedEvent completed:
                    _items.Add(completed.Item);
                    break;
                case CodexTurnCompletedEvent completedTurn:
                    if (!string.IsNullOrWhiteSpace(completedTurn.ThreadId))
                    {
                        _threadId = completedTurn.ThreadId;
                    }
                    if (!string.IsNullOrWhiteSpace(completedTurn.Turn.Id))
                    {
                        _id = completedTurn.Turn.Id;
                    }
                    _status = completedTurn.Turn.Status;
                    _usage = completedTurn.Turn.Usage ?? _usage;
                    _error = completedTurn.Turn.Error;
                    CodexAnswerTracker.MergeTerminalItems(_items, completedTurn.Turn);
                    break;
                case CodexTurnFailedEvent failedTurn:
                    if (!string.IsNullOrWhiteSpace(failedTurn.ThreadId))
                    {
                        _threadId = failedTurn.ThreadId;
                    }
                    if (!string.IsNullOrWhiteSpace(failedTurn.Turn.Id))
                    {
                        _id = failedTurn.Turn.Id;
                    }
                    _status = failedTurn.Turn.Status;
                    _usage = failedTurn.Turn.Usage ?? _usage;
                    _error = failedTurn.Turn.Error;
                    if (failedTurn.Turn.Items.Count > 0)
                    {
                        _items.Clear();
                        _items.AddRange(failedTurn.Turn.Items);
                    }
                    break;
                case CodexThreadErrorEvent { WillRetry: false } threadError:
                    _status = CodexTurnStatus.Failed;
                    _error = threadError.Error;
                    break;
            }

            if (_onThreadId is { } bind && !string.IsNullOrWhiteSpace(_threadId))
            {
                _onThreadId = null;
                bind(_threadId);
            }
        }

        Channel.Writer.TryWrite(evt);
    }

    public void CompleteWriter()
    {
        Channel.Writer.TryComplete();
    }

    public CodexTurnRecord ToRecord()
    {
        lock (_gate)
        {
            return new CodexTurnRecord
            {
                Id = _id,
                Source = _source,
                Status = _status,
                Items = _items.ToArray(),
                Error = _error,
                Usage = _usage,
            };
        }
    }

    public void SeedTurnRecord(CodexTurnRecord turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(turn.Id))
            {
                _id = turn.Id;
            }

            _status = turn.Status;
            _source = turn.Source ?? _source;
            _usage = turn.Usage;
            _error = turn.Error;
            if (turn.Items.Count > 0)
            {
                _items.Clear();
                _items.AddRange(turn.Items);
            }
        }
    }

    public void BindThreadId(string threadId)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return;
        }

        lock (_gate)
        {
            _threadId = threadId;
        }
    }

    public void BindTurnId(string turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId))
        {
            return;
        }

        lock (_gate)
        {
            _id = turnId;
        }
    }

    public void CompleteSuccess(IReadOnlyList<CodexThreadItem> items, CodexUsage usage)
    {
        lock (_gate)
        {
            _status = CodexTurnStatus.Completed;
            _items.Clear();
            _items.AddRange(items);
            _usage = usage;
            _error = null;
        }
    }

    public void CompleteFailure(CodexTurnError error, CodexTurnStatus status)
    {
        lock (_gate)
        {
            _status = status;
            _error = error;
        }
    }

    private bool TryBeginConsumer()
    {
        lock (_gate)
        {
            if (_consumerClaimed)
            {
                return false;
            }

            _consumerClaimed = true;
            return true;
        }
    }

    private void EndConsumer()
    {
        lock (_gate)
        {
            _consumerClaimed = false;
        }
    }

    private static bool TryGetActiveTurnMismatch(CodexJsonRpcException exception, string attemptedTurnId, out string activeTurnId)
    {
        activeTurnId = string.Empty;
        string? message = exception.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        const string prefix = "expected active turn id ";
        int prefixIndex = message.IndexOf(prefix, StringComparison.Ordinal);
        if (prefixIndex < 0)
        {
            return false;
        }

        string remainder = message[(prefixIndex + prefix.Length)..];
        const string separator = " but found ";
        int separatorIndex = remainder.IndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex < 0)
        {
            return false;
        }

        string expectedTurnId = TrimTurnId(remainder[..separatorIndex]);
        string foundTurnId = TrimTurnId(remainder[(separatorIndex + separator.Length)..]);
        if (string.IsNullOrWhiteSpace(foundTurnId)
            || string.Equals(foundTurnId, attemptedTurnId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedTurnId)
            && !string.Equals(expectedTurnId, attemptedTurnId, StringComparison.Ordinal))
        {
            return false;
        }

        activeTurnId = foundTurnId;
        return true;
    }

    private static string TrimTurnId(string value)
        => value.Trim().Trim('`');
}

internal sealed class CodexTurnConsumerGate
{
    private readonly object _gate = new();
    private string? _activeTurnId;

    public ValueTask<Lease> AcquireAsync(string turnId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_activeTurnId is not null)
            {
                throw new InvalidOperationException(
                    $"Turn consumer '{turnId}' cannot start while '{_activeTurnId}' is still active.");
            }

            _activeTurnId = turnId;
            return ValueTask.FromResult(new Lease(this, turnId));
        }
    }

    private void Release(string turnId)
    {
        lock (_gate)
        {
            if (string.Equals(_activeTurnId, turnId, StringComparison.Ordinal))
            {
                _activeTurnId = null;
            }
        }
    }

    internal sealed class Lease : IAsyncDisposable
    {
        private CodexTurnConsumerGate? _owner;
        private readonly string _turnId;

        public Lease(CodexTurnConsumerGate owner, string turnId)
        {
            _owner = owner;
            _turnId = turnId;
        }

        public ValueTask DisposeAsync()
        {
            CodexTurnConsumerGate? owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release(_turnId);
            return ValueTask.CompletedTask;
        }
    }
}
