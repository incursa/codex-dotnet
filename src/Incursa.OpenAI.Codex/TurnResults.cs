using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-0035, REQ-CODEX-SDK-0036, REQ-CODEX-SDK-0037, REQ-CODEX-SDK-0045.

/// <summary>A terminal turn failure with runtime classification and details.</summary>
public sealed class CodexTurnFailedException : CodexException
{
    internal CodexTurnFailedException(CodexTurnRecord turn)
        : base(string.IsNullOrWhiteSpace(turn.Error?.Message) ? $"Turn '{turn.Id}' failed." : turn.Error.Message)
        => Turn = turn;

    /// <summary>The failed turn, including its structured error.</summary>
    public CodexTurnRecord Turn { get; }

    /// <summary>The provider error, when supplied.</summary>
    public CodexTurnError? Error => Turn.Error;
}

/// <summary>Typed output alongside the original response and local repair indicator.</summary>
public sealed record CodexStructuredRunResult<T>(CodexRunResult Run, T Output, bool Repaired);

/// <summary>Failure to decode or validate the final response.</summary>
public sealed class CodexOutputParseException : CodexException
{
    internal CodexOutputParseException(CodexRunResult run, Exception error, Exception? repairError = null)
        : base("Unable to parse the structured response.", error)
    {
        Run = run;
        RepairError = repairError;
    }

    /// <summary>The original unmodified result.</summary>
    public CodexRunResult Run { get; }

    /// <summary>Failure from the optional repair or second parse.</summary>
    public Exception? RepairError { get; }
}

/// <summary>Prices per million tokens, in US dollars.</summary>
public sealed record CodexModelRates(decimal Input, decimal CachedInput, decimal CacheWriteInput, decimal Output)
{
    /// <summary>Uses the standard input rate for cache writes.</summary>
    public CodexModelRates(decimal input, decimal cachedInput, decimal output)
        : this(input, cachedInput, input, output)
    {
    }

    /// <summary>Estimates observed token cost, optionally subtracting an earlier cumulative snapshot.</summary>
    public decimal? EstimateCost(CodexTokenUsageBreakdown usage, CodexTokenUsageBreakdown? before = null)
    {
        ArgumentNullException.ThrowIfNull(usage);
        before ??= new CodexTokenUsageBreakdown();
        if (Input < 0 || CachedInput < 0 || CacheWriteInput < 0 || Output < 0
            || !ValidCounts(usage) || !ValidCounts(before))
        {
            return null;
        }

        long cached = usage.CachedInputTokens - before.CachedInputTokens;
        long writes = usage.CacheWriteInputTokens - before.CacheWriteInputTokens;
        long input = usage.InputTokens - before.InputTokens - cached - writes;
        long output = usage.OutputTokens - before.OutputTokens;
        long reasoning = usage.ReasoningOutputTokens - before.ReasoningOutputTokens;
        if (input < 0 || cached < 0 || writes < 0 || reasoning < 0 || reasoning > output)
        {
            return null;
        }

        return (input * Input + cached * CachedInput + writes * CacheWriteInput + output * Output) / 1_000_000m;
    }

    private static bool ValidCounts(CodexTokenUsageBreakdown usage)
        => usage.CachedInputTokens >= 0 && usage.CacheWriteInputTokens >= 0 && usage.ReasoningOutputTokens >= 0
            && usage.OutputTokens >= usage.ReasoningOutputTokens
            && usage.InputTokens >= (long)usage.CachedInputTokens + usage.CacheWriteInputTokens;
}

public sealed partial class CodexThread
{
    /// <summary>Runs one prompt with a JSON object schema and parses the result locally.</summary>
    public Task<CodexStructuredRunResult<T>> RunStructuredAsync<T>(
        string input, CodexTurnOptions? options = null,
        Func<string, Exception, CancellationToken, ValueTask<string>>? repair = null,
        JsonSerializerOptions? serializerOptions = null, CancellationToken cancellationToken = default)
        => RunStructuredAsync<T>(NormalizeInput(input), options, repair, serializerOptions, cancellationToken);

    /// <summary>Runs structured input. An optional repair is parsed once without another model request.</summary>
    public async Task<CodexStructuredRunResult<T>> RunStructuredAsync<T>(
        IReadOnlyList<CodexInputItem> input, CodexTurnOptions? options = null,
        Func<string, Exception, CancellationToken, ValueTask<string>>? repair = null,
        JsonSerializerOptions? serializerOptions = null, CancellationToken cancellationToken = default)
    {
        serializerOptions = serializerOptions is null ? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        } : new JsonSerializerOptions(serializerOptions);
        serializerOptions.MakeReadOnly(populateMissingResolver: true);
        options ??= new CodexTurnOptions();
        JsonNode schema = options.OutputSchema ?? serializerOptions.GetJsonSchemaAsNode(typeof(T), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (_, node) =>
            {
                if (node is JsonObject field)
                {
                    field.Remove("default");
                }

                if (node is JsonObject obj && obj["properties"] is JsonObject properties)
                {
                    obj["additionalProperties"] = false;
                    obj["required"] = new JsonArray(properties.Select(pair => JsonValue.Create(pair.Key)).ToArray());
                }
                return node;
            },
        });
        if (schema is not JsonObject || (options.OutputSchema is null && schema["type"]?.ToString() != "object"))
        {
            throw new ArgumentException("Structured runs require an object schema.", nameof(options));
        }

        CodexRunResult run = await RunAsync(input, options with { OutputSchema = schema }, cancellationToken).ConfigureAwait(false);
        T Parse(string json) => JsonSerializer.Deserialize<T>(json, serializerOptions) ?? throw new JsonException("Expected a value.");
        string original = run.FinalResponse ?? string.Empty;
        try
        {
            return new(run, Parse(original), false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (repair is null)
            {
                throw new CodexOutputParseException(run, error);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string replacement = await repair(original, error, cancellationToken).ConfigureAwait(false);
                return new(run, Parse(replacement), true);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                throw new CodexOutputParseException(run, error, failure);
            }
        }
    }
}

public sealed partial class CodexTurn
{
    /// <summary>Yields assistant deltas in arrival order and throws on a failed turn.</summary>
    public async IAsyncEnumerable<string> StreamTextAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (CodexThreadEvent evt in StreamAsync(cancellationToken).ConfigureAwait(false))
        {
            switch (evt)
            {
                case CodexAgentMessageDeltaEvent delta:
                    yield return delta.Delta;
                    break;
                case CodexTurnFailedEvent failed:
                    throw new CodexTurnFailedException(failed.Turn);
                case CodexTurnCompletedEvent completed when completed.Turn.Status == CodexTurnStatus.Failed:
                    throw new CodexTurnFailedException(completed.Turn);
                case CodexTurnCompletedEvent:
                    yield break;
            }
        }

        throw new CodexInvalidRequestException("Turn stream ended without a terminal event.");
    }
}

// Keep streamed candidates separate from compact terminal history, which may omit items.
internal sealed class CodexAnswerTracker
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private string? _final;
    private string? _fallback;
    private bool _retrying;

    internal void Observe(CodexThreadEvent evt)
    {
        if (evt is CodexThreadErrorEvent { WillRetry: true })
        {
            _retrying = true;
        }

        if (evt is CodexTurnCompletedEvent completed)
        {
            CodexAgentMessageItem? last = completed.Turn.Items.OfType<CodexAgentMessageItem>().LastOrDefault();
            if (last is not null && !_seen.Contains(last.Id))
            {
                ObserveMessage(last);
            }

            if (completed.Turn.ItemsView == "summary" && last is { Phase: null } && last.Text == _fallback)
            {
                _final = _fallback;
            }
        }
        else if (evt is CodexItemCompletedEvent { Item: CodexAgentMessageItem message })
        {
            ObserveMessage(message);
        }
    }

    private void ObserveMessage(CodexAgentMessageItem message)
    {
        if (message.Id.Length > 0)
        {
            _seen.Add(message.Id);
        }

        if (message.Phase is not (null or CodexMessagePhase.FinalAnswer))
        {
            return;
        }

        if (_retrying)
        {
            _retrying = false;
            _final = _fallback = null;
        }
        if (string.IsNullOrWhiteSpace(message.Text))
        {
            return;
        }

        if (message.Phase == CodexMessagePhase.FinalAnswer)
        {
            _final = message.Text;
        }
        else
        {
            _fallback = message.Text;
        }
    }

    internal static void MergeTerminalItems(List<CodexThreadItem> items, CodexTurnRecord turn)
    {
        if (turn.Items.Count == 0)
        {
            return;
        }

        if (turn.ItemsView != "summary")
        {
            items.Clear();
            items.AddRange(turn.Items);
            return;
        }

        HashSet<string> seen = items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        items.AddRange(turn.Items.Where(item => item.Id.Length == 0 || seen.Add(item.Id)));
    }

    internal string? Resolve(IReadOnlyList<CodexThreadItem> items)
        => _final ?? _fallback ?? CodexResultHelpers.SelectFinalResponse(items.Where(item => !_seen.Contains(item.Id)).ToArray());
}

/// <summary>One child activity or collaboration update observed on a parent turn.</summary>
public sealed record CodexSubAgentUpdate(
    string ItemId, string? AgentThreadId, string? Activity, string? AgentPath,
    CodexCollabAgentTool? Tool, CodexCollabAgentToolCallStatus? ToolStatus, CodexCollabAgentState? State);

public sealed partial class CodexTurn
{
    /// <summary>Projects distinct lifecycle updates from parent turn items without reading child transcripts.</summary>
    public async IAsyncEnumerable<CodexSubAgentUpdate> StreamSubAgentEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        HashSet<CodexSubAgentUpdate> seen = [];
        await foreach (CodexThreadEvent evt in StreamAsync(cancellationToken).ConfigureAwait(false))
        {
            CodexThreadItem? item = evt switch
            {
                CodexItemStartedEvent start => start.Item,
                CodexItemCompletedEvent end => end.Item,
                _ => null,
            };
            if (item is CodexSubAgentActivityItem activity)
            {
                CodexSubAgentUpdate update = new(item.Id, activity.AgentThreadId, activity.Kind, activity.AgentPath, null, null, null);
                if (seen.Add(update))
                {
                    yield return update;
                }
            }
            else if (item is CodexCollabAgentToolCallItem call)
            {
                foreach (string? target in call.ReceiverThreadIds.Union(call.AgentsStates.Keys, StringComparer.Ordinal).DefaultIfEmpty())
                {
                    CodexSubAgentUpdate update = new(item.Id, target, null, null, call.Tool, call.Status,
                        target is null ? null : call.AgentsStates.GetValueOrDefault(target));
                    if (seen.Add(update))
                    {
                        yield return update;
                    }
                }
            }
            if (CodexTurnEventHelpers.IsTerminalTurnEvent(evt))
            {
                yield break;
            }
        }
    }
}

/// <summary>Priced model dimensions for a usage snapshot.</summary>
public sealed record CodexCostGroup(string? Model, string? Speed = null, string? ReasoningEffort = null);

/// <summary>One thread's usage interval. Use an empty baseline only for a fresh thread.</summary>
public sealed record CodexCostInterval(
    string ThreadId,
    IReadOnlyDictionary<CodexCostGroup, CodexTokenUsageBreakdown>? Before,
    IReadOnlyDictionary<CodexCostGroup, CodexTokenUsageBreakdown>? After)
{
    /// <summary>True when the host verified that a child interval excludes other supplied work.</summary>
    public bool Disjoint { get; init; }

    /// <summary>True for account snapshots that may lag behind actual turn activity.</summary>
    public bool AccountSnapshot { get; init; }
}

/// <summary>A reason for missing or uncertain pricing.</summary>
public sealed record CodexCostWarning(string ThreadId, string? Model, string Reason);

/// <summary>Subtotals for priced work only. A missing estimate is distinct from zero cost.</summary>
public sealed record CodexCostEstimate(
    decimal? EstimatedUsd,
    IReadOnlyDictionary<string, decimal> ByModel,
    IReadOnlyDictionary<string, decimal> ByThread,
    IReadOnlyList<CodexCostWarning> Warnings)
{
    /// <summary>Prices observed usage locally, excluding ambiguous or overlapping intervals.</summary>
    public static CodexCostEstimate Calculate(
        CodexCostInterval thread, Func<CodexCostGroup, CodexModelRates?> rates,
        IEnumerable<CodexCostInterval>? children = null)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(rates);
        Dictionary<string, decimal> byModel = new(StringComparer.Ordinal);
        Dictionary<string, decimal> byThread = new(StringComparer.Ordinal);
        List<CodexCostWarning> warnings = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        CodexModelRates validate = new(0, 0, 0);
        foreach (CodexCostInterval interval in (children ?? []).Prepend(thread with { Disjoint = true }))
        {
            string id = interval.ThreadId.Trim();
            void Warn(string reason, string? model = null) => warnings.Add(new(interval.ThreadId, model, reason));
            if (id.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase))
            {
                id = id[9..];
            }

            if (Guid.TryParse(id, out Guid uuid))
            {
                id = uuid.ToString("N");
            }

            if (id.Length == 0)
            {
                Warn("invalid_usage");
                continue;
            }
            if (!interval.Disjoint || !seen.Add(id))
            {
                Warn("overlap");
                continue;
            }
            if (interval.Before is not { } before || interval.After is not { Count: > 0 } after)
            {
                Warn("missing_usage");
                continue;
            }

            if (interval.AccountSnapshot)
            {
                Warn("snapshot_lag");
            }

            if (before.Keys.Any(key => !after.ContainsKey(key)) ||
                after.Any(pair => validate.EstimateCost(pair.Value, before.GetValueOrDefault(pair.Key)) is null))
            {
                Warn("invalid_usage");
                continue;
            }

            bool changed = false;
            foreach ((CodexCostGroup group, CodexTokenUsageBreakdown usage) in after)
            {
                CodexTokenUsageBreakdown prior = before.GetValueOrDefault(group) ?? new();
                if (usage.InputTokens == prior.InputTokens && usage.OutputTokens == prior.OutputTokens)
                {
                    continue;
                }

                changed = true;
                if (string.IsNullOrWhiteSpace(group.Model))
                {
                    Warn("missing_model");
                    continue;
                }
                if (rates(group)?.EstimateCost(usage, prior) is not { } amount)
                {
                    Warn("missing_rate", group.Model);
                    continue;
                }

                byModel[group.Model] = byModel.GetValueOrDefault(group.Model) + amount;
                byThread[interval.ThreadId] = byThread.GetValueOrDefault(interval.ThreadId) + amount;
            }

            if (!changed)
            {
                Warn("missing_usage");
            }
        }

        return new(byModel.Count == 0 ? null : byModel.Values.Sum(), byModel.AsReadOnly(), byThread.AsReadOnly(), warnings.AsReadOnly());
    }
}
