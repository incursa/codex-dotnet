using System.Globalization;
using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-TRANSPORT-0244, REQ-CODEX-SDK-CATALOG-0306, REQ-CODEX-SDK-HELPERS-0315, REQ-CODEX-SDK-HELPERS-0317, REQ-CODEX-SDK-HELPERS-0318, REQ-CODEX-SDK-HELPERS-0319.

internal static class CodexProtocol
{
    public static JsonObject CreateInitializeRequest(CodexClientOptions options)
        => new()
        {
            ["clientInfo"] = new JsonObject
            {
                ["name"] = string.IsNullOrWhiteSpace(options.ClientName) ? "Incursa.OpenAI.Codex" : options.ClientName!,
                ["title"] = string.IsNullOrWhiteSpace(options.ClientTitle) ? "Incursa OpenAI Codex" : options.ClientTitle!,
                ["version"] = string.IsNullOrWhiteSpace(options.ClientVersion)
                    ? typeof(CodexClient).Assembly.GetName().Version?.ToString() ?? "0.0.0"
                    : options.ClientVersion!,
            },
            ["capabilities"] = new JsonObject
            {
                ["experimentalApi"] = true,
            },
        };

    public static CodexRuntimeMetadata NormalizeMetadata(CodexRuntimeMetadata metadata)
    {
        if (metadata.ServerInfo is { Name: not null, Version: not null })
        {
            return metadata;
        }

        (string? name, string? version) = ParseUserAgent(metadata.UserAgent);
        string? resolvedName = metadata.ServerInfo?.Name ?? name;
        string? resolvedVersion = metadata.ServerInfo?.Version ?? version;

        if (string.IsNullOrWhiteSpace(resolvedName) || string.IsNullOrWhiteSpace(resolvedVersion))
        {
            throw new InvalidOperationException("initialize response missing required server identity");
        }

        return metadata with
        {
            ServerInfo = new CodexServerInfo
            {
                Name = resolvedName,
                Version = resolvedVersion,
            },
        };
    }

    public static JsonObject BuildThreadStartParams(CodexThreadOptions? options)
    {
        JsonObject payload = new();
        AddThreadOptions(payload, options, includeSessionStartSource: true, includeThreadSource: true, includePersonality: true, includeServiceName: true, includeHistorySelection: false);
        return payload;
    }

    public static JsonObject BuildThreadResumeParams(string threadId, CodexThreadOptions? options)
    {
        JsonObject payload = new();
        AddThreadOptions(payload, options, includeSessionStartSource: false, includeThreadSource: false, includePersonality: true, includeServiceName: false, includeHistorySelection: true);
        payload["threadId"] = threadId;
        return payload;
    }

    public static JsonObject BuildThreadForkParams(string threadId, CodexThreadForkOptions? options)
    {
        JsonObject payload = new();
        AddThreadOptions(payload, options, includeSessionStartSource: false, includeThreadSource: true, includePersonality: false, includeServiceName: false, includeHistorySelection: true);
        payload["threadId"] = threadId;
        return payload;
    }

    public static JsonObject BuildThreadListParams(CodexThreadListOptions? options)
    {
        JsonObject payload = new();
        if (options is null)
        {
            return payload;
        }

        if (options.CurrentAccountOnly.HasValue)
        {
            payload["currentAccountOnly"] = options.CurrentAccountOnly.Value;
        }

        if (options.IncludedThreadIds is not null)
        {
            payload["includedThreadIds"] = new JsonArray(options.IncludedThreadIds.Select(id => JsonValue.Create(id)).ToArray());
        }

        if (options.ExcludedThreadIds is not null)
        {
            payload["excludedThreadIds"] = new JsonArray(options.ExcludedThreadIds.Select(id => JsonValue.Create(id)).ToArray());
        }

        if (options.Originators is not null)
        {
            payload["originators"] = new JsonArray(options.Originators.Select(id => JsonValue.Create(id)).ToArray());
        }

        if (options.Archived.HasValue)
        {
            payload["archived"] = options.Archived.Value;
        }

        if (!string.IsNullOrWhiteSpace(options.Cursor))
        {
            payload["cursor"] = options.Cursor;
        }

        if (options.WorkingDirectories is { Count: > 0 })
        {
            payload["cwd"] = new JsonArray(options.WorkingDirectories.Select(value => JsonValue.Create(value)).ToArray());
        }
        else if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
        {
            payload["cwd"] = options.WorkingDirectory;
        }

        if (options.Limit.HasValue)
        {
            payload["limit"] = options.Limit.Value;
        }

        if (options.ModelProviders is not null)
        {
            payload["modelProviders"] = new JsonArray(options.ModelProviders.Select(value => JsonValue.Create(value)).ToArray());
        }

        if (!string.IsNullOrWhiteSpace(options.SearchTerm))
        {
            payload["searchTerm"] = options.SearchTerm;
        }

        if (options.SortKey is not null)
        {
            payload["sortKey"] = options.SortKey.Value switch
        {
            CodexThreadSortKey.CreatedAt => "created_at",
            CodexThreadSortKey.RecencyAt => "recency_at",
            CodexThreadSortKey.SectionPosition => "section_position",
            _ => "updated_at",
        };
        }

        if (options.SortDirection is not null)
        {
            payload["sortDirection"] = MapThreadSortDirection(options.SortDirection.Value);
        }

        if (options.SourceKinds is { Count: > 0 })
        {
            payload["sourceKinds"] = new JsonArray(options.SourceKinds.Select(value => JsonValue.Create(MapThreadSourceKind(value))).ToArray());
        }

        if (options.UseStateDbOnly.HasValue)
        {
            payload["useStateDbOnly"] = options.UseStateDbOnly.Value;
        }

        if (options.HasSectionId)
        {
            payload["sectionId"] = options.SectionId;
        }

        return payload;
    }

    public static JsonObject BuildThreadReadParams(string threadId, CodexThreadReadOptions? options)
        => new()
        {
            ["threadId"] = threadId,
            ["includeTurns"] = options?.IncludeTurns ?? false,
        };

    public static JsonObject BuildThreadArchiveParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadUnarchiveParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadNameParams(string threadId, string name)
        => new()
        {
            ["threadId"] = threadId,
            ["name"] = name,
        };

    public static JsonObject BuildThreadCompactParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadGoalGetParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadGoalSetParams(
        string threadId,
        string? objective,
        CodexThreadGoalStatus? status,
        long? tokenBudget,
        bool tokenBudgetSpecified)
    {
        JsonObject payload = new() { ["threadId"] = threadId };
        if (objective is not null)
        {
            payload["objective"] = objective;
        }

        if (status.HasValue)
        {
            payload["status"] = MapThreadGoalStatus(status.Value);
        }

        if (tokenBudgetSpecified)
        {
            payload["tokenBudget"] = tokenBudget.HasValue ? JsonValue.Create(tokenBudget.Value) : null;
        }

        return payload;
    }

    public static JsonObject BuildThreadGoalClearParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadRollbackParams(string threadId, int numTurns)
        => new()
        {
            ["threadId"] = threadId,
            ["numTurns"] = numTurns,
        };

    public static JsonObject BuildThreadUnsubscribeParams(string threadId)
        => new() { ["threadId"] = threadId };

    public static JsonObject BuildThreadMetadataUpdateParams(string threadId, CodexGitInfo? gitInfo)
        => new()
        {
            ["threadId"] = threadId,
            ["gitInfo"] = gitInfo is null ? null : BuildGitInfoPayload(gitInfo),
        };

    public static JsonObject BuildThreadMetadataUpdateParams(string threadId, CodexThreadMetadataGitInfoUpdate gitInfo)
        => new()
        {
            ["threadId"] = threadId,
            ["gitInfo"] = BuildThreadMetadataGitInfoUpdatePayload(gitInfo),
        };

    public static JsonObject BuildThreadShellCommandParams(string threadId, string command)
        => new()
        {
            ["threadId"] = threadId,
            ["command"] = command,
        };

    public static JsonObject BuildModelListParams(CodexModelListOptions? options)
    {
        JsonObject payload = new() { ["includeHidden"] = options?.IncludeHidden ?? false };
        if (options?.ModelProvider is not null)
        {
            payload["modelProvider"] = options.ModelProvider;
        }

        if (options?.Cursor is not null)
        {
            payload["cursor"] = options.Cursor;
        }

        if (options?.Limit is not null)
        {
            payload["limit"] = options.Limit.Value;
        }

        return payload;
    }

    public static JsonObject BuildApiKeyLoginParams(string apiKey)
        => new()
        {
            ["type"] = "apiKey",
            ["apiKey"] = apiKey,
        };

    public static JsonObject BuildChatGptLoginParams(bool? codexStreamlinedLogin)
    {
        JsonObject payload = new() { ["type"] = "chatgpt" };
        if (codexStreamlinedLogin.HasValue)
        {
            payload["codexStreamlinedLogin"] = codexStreamlinedLogin.Value;
        }

        return payload;
    }

    public static JsonObject BuildChatGptDeviceCodeLoginParams()
        => new() { ["type"] = "chatgptDeviceCode" };

    public static JsonObject BuildChatGptAuthTokensLoginParams(
        string accessToken,
        string chatGptAccountId,
        string? chatGptPlanType)
    {
        JsonObject payload = new()
        {
            ["type"] = "chatgptAuthTokens",
            ["accessToken"] = accessToken,
            ["chatgptAccountId"] = chatGptAccountId,
        };

        if (!string.IsNullOrWhiteSpace(chatGptPlanType))
        {
            payload["chatgptPlanType"] = chatGptPlanType;
        }

        return payload;
    }

    public static JsonObject BuildCancelLoginParams(string loginId)
        => new() { ["loginId"] = loginId };

    public static JsonObject BuildAccountReadParams(bool refreshToken)
        => new() { ["refreshToken"] = refreshToken };

    public static JsonObject BuildTurnStartParams(
        string? threadId,
        IReadOnlyList<CodexInputItem> input,
        CodexTurnOptions? options)
    {
        JsonObject payload = BuildTurnOptionsPayload(options);
        if (!string.IsNullOrWhiteSpace(threadId))
        {
            payload["threadId"] = threadId;
        }

        CodexExternalMessageInput[] externalMessages = input.OfType<CodexExternalMessageInput>().ToArray();
        if (externalMessages.Length > 1)
        {
            throw new NotSupportedException("A turn/start request supports at most one external tool output.");
        }

        if (externalMessages.Length == 1 && input.Count != 1)
        {
            throw new NotSupportedException("External tool output must be the complete turn input.");
        }

        if (externalMessages is [{ } externalMessage])
        {
            if (string.IsNullOrWhiteSpace(externalMessage.ToolName))
            {
                throw new ArgumentException("External message tool name must not be empty.", nameof(input));
            }

            payload["toolOutput"] = new JsonObject
            {
                ["name"] = externalMessage.ToolName,
                ["namespace"] = string.IsNullOrWhiteSpace(externalMessage.Namespace) ? null : externalMessage.Namespace,
                ["output"] = externalMessage.StructuredContent?.DeepClone() ?? JsonValue.Create(externalMessage.Content),
            };
            if (externalMessage.Retain)
            {
                payload["toolOutput"]!["retain"] = true;
            }

            if (externalMessage.Kind is not null)
            {
                payload["toolOutput"]!["kind"] = externalMessage.Kind;
            }

            payload["input"] = BuildInputPayload(input.Where(item => item is not CodexExternalMessageInput).ToArray());
        }
        else
        {
            payload["input"] = BuildInputPayload(input);
        }
        return payload;
    }

    public static JsonObject BuildTurnSteerParams(
        string threadId, string turnId, IReadOnlyList<CodexInputItem> input, CodexSteerRequest? request = null)
    {
        JsonObject payload = new()
        {
            ["threadId"] = threadId,
            ["expectedTurnId"] = turnId,
            ["input"] = BuildInputPayload(input),
        };
        if (request is not null)
        {
            AddSubmissionMetadata(payload, request.ClientUserMessageId, request.ClientMetadata, request.ClientMetadataPatch, request.AdditionalContext);
        }

        return payload;
    }

    private static void AddSubmissionMetadata(JsonObject payload, string? messageId,
        IReadOnlyDictionary<string, string>? metadata, IReadOnlyDictionary<string, string>? patch,
        IReadOnlyDictionary<string, CodexAdditionalContext>? context)
    {
        if (metadata is not null)
        {
            payload["responsesapiClientMetadata"] = System.Text.Json.JsonSerializer.SerializeToNode(metadata);
        }

        if (patch is not null)
        {
            payload["responsesapiClientMetadataPatch"] = System.Text.Json.JsonSerializer.SerializeToNode(patch);
        }

        if (messageId is not null)
        {
            payload["clientUserMessageId"] = messageId;
        }

        if (context is null)
        {
            return;
        }

        JsonObject sources = new();
        foreach ((string key, CodexAdditionalContext entry) in context)
        {
            if (key == "deferred_world_state_keys" || (entry.Application && entry.Name is not null))
            {
                throw new ArgumentException("Reserved context source or named application context.", nameof(context));
            }

            JsonObject item = new() { ["value"] = entry.Value, ["kind"] = entry.Application ? "application" : "untrusted" };
            if (entry.Name is not null)
            {
                item["name"] = entry.Name;
            }

            sources[key] = item;
        }

        payload["additionalContext"] = sources;
    }

    internal static JsonObject BuildTurnSettingsParams(string threadId, string turnId, CodexTurnSettings settings)
    {
        JsonObject result = BuildTurnOptionsPayload(new CodexTurnOptions
        {
            ApprovalsReviewer = settings.ApprovalsReviewer,
            Model = settings.Model,
            Effort = settings.Effort,
            Summary = settings.Summary,
        });
        if (settings.HasServiceTier)
        {
            result["serviceTier"] = settings.ServiceTier is { } tier ? MapServiceTier(tier) : null;
        }

        result["threadId"] = threadId;
        result["turnId"] = turnId;
        return result;
    }

    public static JsonObject BuildTurnInterruptParams(string threadId, string turnId)
        => new()
        {
            ["threadId"] = threadId,
            ["turnId"] = turnId,
        };

    internal static IReadOnlyList<CodexInputItem> NormalizePrompt(IReadOnlyList<CodexInputItem> input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CodexInputItem[] items = input.ToArray();
        int first = Array.FindIndex(items, item => item is CodexTextInput);
        if (first >= 0 && items[first] is CodexTextInput text && text.Text.StartsWith('\uFEFF'))
        {
            items[first] = text with { Text = text.Text[1..] };
        }

        if (items.All(item => item is CodexTextInput part && string.IsNullOrWhiteSpace(part.Text)))
        {
            throw new ArgumentException("A prompt cannot be blank.", nameof(input));
        }

        return items;
    }

    private static JsonObject BuildImage(string type, string location, string? fileId, string? detail)
    {
        if (fileId is not null && (string.IsNullOrWhiteSpace(fileId) || !string.IsNullOrEmpty(location)))
        {
            throw new ArgumentException("Supply a single image reference.", nameof(fileId));
        }

        JsonObject result = new() { ["type"] = type };
        if (fileId is not null)
        {
            result["fileId"] = fileId;
        }
        else
        {
            result[type == "image" ? "url" : "path"] = location;
        }

        if (detail is not null)
        {
            result["detail"] = detail;
        }

        return result;
    }

    public static JsonArray BuildInputPayload(IReadOnlyList<CodexInputItem> input)
    {
        JsonArray payload = new();
        foreach (CodexInputItem item in input)
        {
            payload.Add(item switch
            {
                CodexTextInput text => new JsonObject { ["type"] = "text", ["text"] = text.Text, ["text_elements"] = new JsonArray() },
                CodexImageInput image => BuildImage("image", image.Url, image.FileId, image.Detail),
                CodexLocalImageInput localImage => BuildImage("localImage", localImage.Path, null, localImage.Detail),
                CodexSkillInput skill => new JsonObject { ["type"] = "skill", ["name"] = skill.Name, ["path"] = skill.Path },
                CodexMentionInput mention => new JsonObject { ["type"] = "mention", ["name"] = mention.Name, ["path"] = mention.Path },
                CodexExternalMessageInput => throw new NotSupportedException("External messages are serialized as turn/start.toolOutput."),
                _ => new JsonObject { ["type"] = item.Type },
            });
        }

        return payload;
    }

    public static JsonObject BuildConfigPayload(CodexConfigObject? config)
    {
        JsonObject payload = new();
        if (config is null)
        {
            return payload;
        }

        foreach (KeyValuePair<string, CodexConfigValue> pair in config.Values)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key))
            {
                payload[pair.Key] = ToJsonNode(pair.Value);
            }
        }

        return payload;
    }

    public static CodexThreadEvent ParseThreadEvent(JsonObject message)
    {
        JsonObject payload = message;
        string normalizedType = NormalizeEventType(GetString(message, "type") ?? GetString(message, "method"));
        if (message.TryGetPropertyValue("params", out JsonNode? paramsNode) && paramsNode is JsonObject paramsObject)
        {
            payload = paramsObject;
        }

        return normalizedType switch
        {
            "modelProvider.authRecoveryStarted" or "modelProvider.authRecoveryCompleted" => new CodexAuthRecoveryEvent(
                GetString(payload, "threadId") ?? string.Empty, GetString(payload, "turnId") ?? string.Empty,
                GetString(payload, "provider") ?? string.Empty, GetString(payload, "message") ?? string.Empty,
                normalizedType == "modelProvider.authRecoveryCompleted"),
            "model.safetyBuffering.updated" => new CodexModelSafetyBufferingUpdatedEvent(
                GetString(payload, "threadId") ?? string.Empty, GetString(payload, "turnId") ?? string.Empty,
                GetString(payload, "model") ?? string.Empty, GetBool(payload, "showBufferingUi") ?? false,
                GetString(payload, "fasterModel"), GetStringList(payload, "useCases") ?? [], GetStringList(payload, "reasons") ?? []),
            "model.list.changed" => new CodexModelListChangedEvent(GetString(payload, "modelProvider") ?? string.Empty),
            "thread.deleted" => new CodexThreadDeletedEvent(GetString(payload, "threadId") ?? string.Empty),
            "thread.section.changed" => new CodexThreadSectionChangedEvent(GetString(payload, "threadId") ?? string.Empty, GetString(payload, "sectionId")),
            "thread.readState.changed" => new CodexThreadReadStateChangedEvent(GetString(payload, "threadId") ?? string.Empty, ParseReadState(payload["readState"]!.AsObject())),
            "thread.started" => new CodexThreadStartedEvent { Thread = ParseThreadSummary(GetObject(payload, "thread") ?? payload) },
            "turn.started" => new CodexTurnStartedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Turn = ParseTurnRecord(GetObject(payload, "turn") ?? payload),
            },
            "turn.completed" when GetString(GetObject(payload, "turn") ?? payload, "status") == "failed" => new CodexTurnFailedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Turn = ParseTerminalTurnRecord(payload, CodexTurnStatus.Failed),
            },
            "turn.completed" => new CodexTurnCompletedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Turn = ParseTerminalTurnRecord(payload, CodexTurnStatus.Completed),
            },
            "turn.failed" => new CodexTurnFailedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Turn = ParseTerminalTurnRecord(payload, CodexTurnStatus.Failed),
            },
            "item.started" => new CodexItemStartedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Item = ParseThreadItem(GetObject(payload, "item") ?? payload),
                StartedAtMs = GetLongAny(payload, "startedAtMs", "started_at_ms") ?? 0,
            },
            "item.updated" => new CodexItemUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Item = ParseThreadItem(GetObject(payload, "item") ?? payload),
                CompletedAtMs = GetLongAny(payload, "completedAtMs") ?? 0,
            },
            "item.completed" => new CodexItemCompletedEvent
            {
                ContentTokenCount = GetLongAny(payload, "contentTokenCount"),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Item = ParseThreadItem(GetObject(payload, "item") ?? payload),
                CompletedAtMs = GetLongAny(payload, "completedAtMs", "completed_at_ms") ?? 0,
            },
            "item.autoApprovalReview.started" => new CodexItemAutoApprovalReviewStartedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ReviewId = GetString(payload, "reviewId") ?? string.Empty,
                TargetItemId = GetString(payload, "targetItemId"),
                StartedAtMs = GetLongAny(payload, "startedAtMs") ?? 0,
                Action = GetNode(payload, "action")?.DeepClone(),
                Review = GetNode(payload, "review")?.DeepClone(),
            },
            "item.autoApprovalReview.completed" => new CodexItemAutoApprovalReviewCompletedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ReviewId = GetString(payload, "reviewId") ?? string.Empty,
                TargetItemId = GetString(payload, "targetItemId"),
                StartedAtMs = GetLongAny(payload, "startedAtMs") ?? 0,
                CompletedAtMs = GetLongAny(payload, "completedAtMs") ?? 0,
                DecisionSource = GetString(payload, "decisionSource") ?? string.Empty,
                Action = GetNode(payload, "action")?.DeepClone(),
                Review = GetNode(payload, "review")?.DeepClone(),
            },
            "item.agentMessage.delta" => new CodexAgentMessageDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "item.commandExecution.outputDelta" => new CodexCommandExecutionOutputDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "item.commandExecution.terminalInteraction" => new CodexCommandExecutionTerminalInteractionEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                ProcessId = GetString(payload, "processId") ?? GetString(payload, "process_id") ?? string.Empty,
                Stdin = GetString(payload, "stdin") ?? string.Empty,
            },
            "item.fileChange.outputDelta" => new CodexFileChangeOutputDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "item.fileChange.patchUpdated" => new CodexFileChangePatchUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Changes = ParseFileUpdateChanges(GetNode(payload, "changes")),
            },
            "item.mcpToolCall.progress" => new CodexMcpToolCallProgressEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Message = GetString(payload, "message") ?? string.Empty,
            },
            "item.reasoning.textDelta" => new CodexReasoningTextDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                ContentIndex = GetInt(payload, "contentIndex") ?? 0,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "item.reasoning.summaryPartAdded" => new CodexReasoningSummaryPartAddedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                SummaryIndex = GetInt(payload, "summaryIndex") ?? 0,
            },
            "item.reasoning.summaryTextDelta" => new CodexReasoningSummaryTextDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                SummaryIndex = GetInt(payload, "summaryIndex") ?? 0,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "error" => new CodexThreadErrorEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId"),
                WillRetry = GetBool(payload, "willRetry") ?? false,
                Error = ParseTurnError(GetObject(payload, "error") ?? payload),
            },
            "thread.status.changed" => new CodexThreadStatusChangedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Status = ParseThreadStatus(GetObject(payload, "status")),
            },
            "thread.archived" => new CodexThreadArchivedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.closed" => new CodexThreadClosedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.compacted" => new CodexThreadCompactedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
            },
            "thread.name.updated" => new CodexThreadNameUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                ThreadName = GetString(payload, "threadName"),
            },
            "thread.tokenUsage.updated" => new CodexThreadTokenUsageUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                TokenUsage = ParseUsage(GetObject(payload, "tokenUsage")) ?? new CodexUsage(),
            },
            "thread.unarchived" => new CodexThreadUnarchivedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.settings.updated" => new CodexThreadSettingsUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                ThreadSettings = GetObject(payload, "threadSettings")?.DeepClone().AsObject(),
            },
            "turn.diff.updated" => new CodexTurnDiffUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Diff = GetString(payload, "diff") ?? string.Empty,
            },
            "account.rateLimits.updated" => new CodexAccountRateLimitsUpdatedEvent
            {
                RateLimits = ParseRateLimitSnapshot(
                    GetObjectAny(payload, "rateLimits", "rate_limits") ?? payload,
                    fallbackLimitId: null),
            },
            "thread.goal.updated" => new CodexThreadGoalUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId"),
                Goal = ParseThreadGoal(GetObject(payload, "goal") ?? payload),
            },
            "thread.goal.cleared" => new CodexThreadGoalClearedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "turn.plan.updated" => new CodexTurnPlanUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Explanation = GetString(payload, "explanation"),
                Plan = ParseTurnPlanSteps(payload),
            },
            "item.plan.delta" => new CodexPlanDeltaEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                ItemId = GetString(payload, "itemId") ?? string.Empty,
                Delta = GetString(payload, "delta") ?? string.Empty,
            },
            "hook.started" => new CodexHookStartedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId"),
                Run = ParseHookRunSummary(GetObject(payload, "run") ?? payload),
            },
            "hook.completed" => new CodexHookCompletedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId"),
                Run = ParseHookRunSummary(GetObject(payload, "run") ?? payload),
            },
            "process.outputDelta" => new CodexProcessOutputDeltaEvent
            {
                CapReached = GetBool(payload, "capReached") ?? false,
                DeltaBase64 = GetString(payload, "deltaBase64") ?? string.Empty,
                ProcessHandle = GetString(payload, "processHandle") ?? string.Empty,
                Stream = ParseProcessOutputStream(GetString(payload, "stream")),
            },
            "command.exec.outputDelta" => new CodexCommandExecOutputDeltaEvent
            {
                CapReached = GetBool(payload, "capReached") ?? false,
                DeltaBase64 = GetString(payload, "deltaBase64") ?? string.Empty,
                ProcessId = GetString(payload, "processId") ?? GetString(payload, "process_id") ?? string.Empty,
                Stream = ParseProcessOutputStream(GetString(payload, "stream")),
            },
            "process.exited" => new CodexProcessExitedEvent
            {
                ExitCode = GetInt(payload, "exitCode") ?? GetInt(payload, "exit_code") ?? 0,
                ProcessHandle = GetString(payload, "processHandle") ?? string.Empty,
                Stderr = GetString(payload, "stderr") ?? string.Empty,
                StderrCapReached = GetBool(payload, "stderrCapReached") ?? false,
                Stdout = GetString(payload, "stdout") ?? string.Empty,
                StdoutCapReached = GetBool(payload, "stdoutCapReached") ?? false,
            },
            "warning" => new CodexWarningEvent
            {
                Message = GetString(payload, "message") ?? string.Empty,
                ThreadId = GetString(payload, "threadId"),
            },
            "configWarning" => new CodexConfigWarningEvent
            {
                Details = GetString(payload, "details"),
                Path = GetString(payload, "path"),
                Range = ParseTextRange(GetObject(payload, "range")),
                Summary = GetString(payload, "summary") ?? string.Empty,
            },
            "deprecationNotice" => new CodexDeprecationNoticeEvent
            {
                Details = GetString(payload, "details"),
                Summary = GetString(payload, "summary") ?? string.Empty,
            },
            "guardianWarning" => new CodexGuardianWarningEvent
            {
                Message = GetString(payload, "message") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "account.updated" => new CodexAccountUpdatedEvent
            {
                Reason = GetString(payload, "reason"),
                AuthMode = ParseAuthMode(GetString(payload, "authMode")),
                PlanType = ParsePlanType(GetString(payload, "planType")),
            },
            "account.login.completed" => new CodexAccountLoginCompletedEvent
            {
                Error = GetString(payload, "error"),
                LoginId = GetString(payload, "loginId"),
                Success = GetBool(payload, "success") ?? false,
            },
            "serverRequest.resolved" => new CodexServerRequestResolvedEvent
            {
                RequestId = GetStringOrScalar(payload, "requestId") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "app.list.updated" => new CodexAppListUpdatedEvent
            {
                Data = GetNode(payload, "data") is JsonArray appArray
                    ? appArray.OfType<JsonObject>().Select(app => app.DeepClone().AsObject()).ToArray()
                    : [],
            },
            "skills.changed" => new CodexSkillsChangedEvent(),
            "fs.changed" => new CodexFsChangedEvent
            {
                ChangedPaths = GetStringList(payload, "changedPaths") ?? [],
                WatchId = GetString(payload, "watchId") ?? string.Empty,
            },
            "externalAgentConfig.import.completed" => new CodexExternalAgentConfigImportCompletedEvent(),
            "fuzzyFileSearch.sessionCompleted" => new CodexFuzzyFileSearchSessionCompletedEvent
            {
                SessionId = GetString(payload, "sessionId") ?? string.Empty,
            },
            "fuzzyFileSearch.sessionUpdated" => new CodexFuzzyFileSearchSessionUpdatedEvent
            {
                Files = ParseFuzzyFileSearchResults(GetNode(payload, "files")),
                Query = GetString(payload, "query") ?? string.Empty,
                SessionId = GetString(payload, "sessionId") ?? string.Empty,
            },
            "mcpServer.oauthLogin.completed" => new CodexMcpServerOauthLoginCompletedEvent
            {
                Error = GetString(payload, "error"),
                Name = GetString(payload, "name") ?? string.Empty,
                Success = GetBool(payload, "success") ?? false,
            },
            "mcpServer.startupStatus.updated" => new CodexMcpServerStartupStatusUpdatedEvent
            {
                ThreadId = GetString(payload, "threadId"),
                EnvironmentId = GetString(payload, "environmentId"),
                DurationMs = GetLongAny(payload, "durationMs"),
                Error = GetString(payload, "error"),
                Name = GetString(payload, "name") ?? string.Empty,
                Status = ParseMcpServerStartupState(GetString(payload, "status")),
            },
            "remoteControl.status.changed" => new CodexRemoteControlStatusChangedEvent
            {
                EnvironmentId = GetString(payload, "environmentId"),
                InstallationId = GetString(payload, "installationId") ?? string.Empty,
                Status = ParseRemoteControlConnectionStatus(GetString(payload, "status")),
            },
            "windowsSandbox.setupCompleted" => new CodexWindowsSandboxSetupCompletedEvent
            {
                Error = GetString(payload, "error"),
                Mode = ParseWindowsSandboxSetupMode(GetString(payload, "mode")),
                Success = GetBool(payload, "success") ?? false,
            },
            "windows.worldWritableWarning" => new CodexWindowsWorldWritableWarningEvent
            {
                ExtraCount = GetInt(payload, "extraCount") ?? 0,
                FailedScan = GetBool(payload, "failedScan") ?? false,
                SamplePaths = GetStringList(payload, "samplePaths") ?? [],
            },
            "model.rerouted" => new CodexModelReroutedEvent
            {
                FromModel = GetString(payload, "fromModel") ?? string.Empty,
                Reason = ParseModelRerouteReason(GetString(payload, "reason")),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                ToModel = GetString(payload, "toModel") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
            },
            "model.verification" => new CodexModelVerificationEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Verifications = ParseModelVerificationValues(GetNode(payload, "verifications")),
            },
            "thread.realtime.started" => new CodexThreadRealtimeStartedEvent
            {
                RealtimeSessionId = GetString(payload, "realtimeSessionId"),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                Version = ParseRealtimeConversationVersion(GetString(payload, "version")),
            },
            "thread.realtime.itemAdded" => new CodexThreadRealtimeItemAddedEvent
            {
                Item = GetNode(payload, "item")?.DeepClone(),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.transcript.delta" => new CodexThreadRealtimeTranscriptDeltaEvent
            {
                Delta = GetString(payload, "delta") ?? string.Empty,
                Role = GetString(payload, "role") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.transcript.done" => new CodexThreadRealtimeTranscriptDoneEvent
            {
                Role = GetString(payload, "role") ?? string.Empty,
                Text = GetString(payload, "text") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.outputAudio.delta" => new CodexThreadRealtimeOutputAudioDeltaEvent
            {
                Audio = ParseThreadRealtimeAudioChunk(GetObject(payload, "audio")),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.sdp" => new CodexThreadRealtimeSdpEvent
            {
                Sdp = GetString(payload, "sdp") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.error" => new CodexThreadRealtimeErrorEvent
            {
                Message = GetString(payload, "message") ?? string.Empty,
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "thread.realtime.closed" => new CodexThreadRealtimeClosedEvent
            {
                Reason = GetString(payload, "reason"),
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
            },
            "rawResponseItem.completed" => new CodexRawResponseItemCompletedEvent
            {
                ThreadId = GetString(payload, "threadId") ?? string.Empty,
                TurnId = GetString(payload, "turnId") ?? string.Empty,
                Item = GetNode(payload, "item")?.DeepClone(),
            },
            _ => new CodexUnknownThreadEvent(normalizedType) { RawPayload = payload },
        };
    }

    public static CodexThreadSummary ParseThreadSummary(JsonObject payload)
    {
        return new CodexThreadSummary
        {
            Id = GetString(payload, "id") ?? GetString(payload, "thread_id") ?? GetString(payload, "threadId") ?? string.Empty,
            Name = GetString(payload, "name"),
            Model = GetString(payload, "model"),
            ReasoningEffort = GetString(payload, "reasoningEffort") is { } effort ? ParseReasoningEffort(effort) : null,
            SectionId = GetString(GetObject(payload, "section"), "id"),
            ParentThreadId = GetString(payload, "parentThreadId"),
            Originator = GetString(payload, "originator"),
            RecencyAt = ParseNullableDateTimeOffset(payload, "recencyAt"),
            Preview = GetString(payload, "preview") ?? string.Empty,
            Status = ParseThreadStatus(GetObject(payload, "status")),
            ModelProvider = GetString(payload, "modelProvider") ?? string.Empty,
            CreatedAt = ParseDateTimeOffset(payload, "createdAt"),
            UpdatedAt = ParseDateTimeOffset(payload, "updatedAt"),
            Ephemeral = GetBool(payload, "ephemeral") ?? false,
            CliVersion = GetString(payload, "cliVersion") ?? string.Empty,
            Cwd = GetString(payload, "cwd") ?? string.Empty,
            Path = GetString(payload, "path"),
            SessionId = GetString(payload, "sessionId") ?? string.Empty,
            ForkedFromId = GetString(payload, "forkedFromId"),
            Source = ParseSessionSource(GetNode(payload, "source")),
            ThreadSource = ParseThreadSource(GetString(payload, "threadSource")),
            SessionStartSource = ParseThreadStartSource(GetString(payload, "sessionStartSource")),
            AgentRole = GetString(payload, "agentRole"),
            AgentNickname = GetString(payload, "agentNickname"),
            GitInfo = ParseGitInfo(GetObject(payload, "gitInfo")),
        };
    }

    public static CodexThreadSnapshot ParseThreadSnapshot(JsonObject payload)
    {
        CodexThreadSummary summary = ParseThreadSummary(payload);
        IReadOnlyList<CodexTurnRecord> turns = [];
        if (payload.TryGetPropertyValue("turns", out JsonNode? turnsNode) && turnsNode is JsonArray turnsArray)
        {
            turns = turnsArray.OfType<JsonObject>().Select(ParseTurnRecord).ToArray();
        }

        return new CodexThreadSnapshot
        {
            Id = summary.Id,
            Name = summary.Name,
            Model = summary.Model,
            ReasoningEffort = summary.ReasoningEffort,
            SectionId = summary.SectionId,
            ParentThreadId = summary.ParentThreadId,
            Originator = summary.Originator,
            RecencyAt = summary.RecencyAt,
            Preview = summary.Preview,
            Status = summary.Status,
            ModelProvider = summary.ModelProvider,
            CreatedAt = summary.CreatedAt,
            UpdatedAt = summary.UpdatedAt,
            Ephemeral = summary.Ephemeral,
            CliVersion = summary.CliVersion,
            Cwd = summary.Cwd,
            Path = summary.Path,
            SessionId = summary.SessionId,
            ForkedFromId = summary.ForkedFromId,
            Source = summary.Source,
            ThreadSource = summary.ThreadSource,
            SessionStartSource = summary.SessionStartSource,
            AgentRole = summary.AgentRole,
            AgentNickname = summary.AgentNickname,
            GitInfo = summary.GitInfo,
            Turns = turns,
        };
    }

    public static CodexThreadHandleState ParseThreadHandleState(JsonObject payload, CodexThreadOptions? defaults)
        => new(ParseThreadSnapshot(GetObject(payload, "thread") ?? payload), defaults);

    internal static CodexThreadReadState ParseReadState(JsonObject state)
        => new(GetString(state, "revision") ?? string.Empty, GetString(GetObject(state, "firstUnread"), "type"),
            GetString(GetObject(state, "firstUnread"), "turnId"));

    public static CodexThreadListResult ParseThreadListResult(JsonNode? node)
    {
        if (node is not JsonObject payload)
        {
            return new CodexThreadListResult();
        }

        JsonNode? listNode = GetNode(payload, "data") ?? GetNode(payload, "threads");
        IReadOnlyList<CodexThreadSummary> threads = listNode is JsonArray array ? array.OfType<JsonObject>().Select(ParseThreadSummary).ToArray() : [];

        return new CodexThreadListResult
        {
            ReadStates = GetObject(payload, "readStates")?.ToDictionary(pair => pair.Key,
                pair => ParseReadState(pair.Value!.AsObject()), StringComparer.Ordinal),
            BackwardsCursor = GetString(payload, "backwardsCursor"),
            Threads = threads,
            NextCursor = GetString(payload, "nextCursor"),
        };
    }

    public static CodexModelListResult ParseModelListResult(JsonNode? node)
    {
        if (node is not JsonObject payload)
        {
            return new CodexModelListResult();
        }

        JsonNode? listNode = GetNode(payload, "data") ?? GetNode(payload, "models");
        IReadOnlyList<CodexModel> models = listNode is JsonArray array ? array.OfType<JsonObject>().Select(ParseModel).ToArray() : [];

        return new CodexModelListResult
        {
            Models = models,
            NextCursor = GetString(payload, "nextCursor"),
        };
    }

    public static CodexLoginResult ParseLoginResult(JsonNode? node)
    {
        if (node is not JsonObject payload)
        {
            return new CodexUnknownLoginResult("unknown");
        }

        string type = GetString(payload, "type") ?? "unknown";
        return type switch
        {
            "amazonBedrock" => new CodexBedrockLoginResult(),
            "apiKey" => new CodexApiKeyLoginResult(),
            "chatgpt" => new CodexChatGptLoginResult
            {
                LoginId = GetString(payload, "loginId") ?? string.Empty,
                AuthUrl = GetString(payload, "authUrl") ?? string.Empty,
            },
            "chatgptDeviceCode" => new CodexChatGptDeviceCodeLoginResult
            {
                LoginId = GetString(payload, "loginId") ?? string.Empty,
                VerificationUrl = GetString(payload, "verificationUrl") ?? string.Empty,
                UserCode = GetString(payload, "userCode") ?? string.Empty,
            },
            "chatgptAuthTokens" => new CodexChatGptAuthTokensLoginResult(),
            _ => new CodexUnknownLoginResult(type)
            {
                RawPayload = payload.DeepClone().AsObject(),
            },
        };
    }

    public static CodexCancelLoginResult ParseCancelLoginResult(JsonNode? node)
        => new()
        {
            Status = node is JsonObject payload
                ? ParseLoginCancelStatus(GetString(payload, "status"))
                : CodexLoginCancelStatus.Unknown,
        };

    public static CodexAccountReadResult ParseAccountReadResult(JsonNode? node)
    {
        if (node is not JsonObject payload)
        {
            return new CodexAccountReadResult();
        }

        return new CodexAccountReadResult
        {
            UserId = GetString(payload, "userId"),
            Account = ParseAccount(GetObject(payload, "account")),
            RequiresOpenAIAuth = GetBool(payload, "requiresOpenaiAuth") ?? false,
        };
    }

    public static CodexAccountRateLimitsResult ParseAccountRateLimitsResult(JsonNode? node)
    {
        if (node is not JsonObject payload)
        {
            return new CodexAccountRateLimitsResult();
        }

        List<CodexRateLimitSnapshot> rateLimits = [];
        Dictionary<string, CodexRateLimitSnapshot> byLimitId = new(StringComparer.Ordinal);

        void AddSnapshot(CodexRateLimitSnapshot snapshot, string? limitIdKey)
        {
            string? limitId = string.IsNullOrWhiteSpace(snapshot.LimitId) ? limitIdKey : snapshot.LimitId;
            string? dictionaryKey = string.IsNullOrWhiteSpace(limitIdKey) ? limitId : limitIdKey;
            if (string.IsNullOrWhiteSpace(dictionaryKey))
            {
                rateLimits.Add(snapshot);
                return;
            }

            CodexRateLimitSnapshot normalized = string.Equals(limitId, snapshot.LimitId, StringComparison.Ordinal)
                ? snapshot
                : snapshot with { LimitId = limitId };
            if (byLimitId.TryAdd(dictionaryKey, normalized))
            {
                rateLimits.Add(normalized);
            }
        }

        if (GetObjectAny(payload, "rateLimitsByLimitId", "rate_limits_by_limit_id") is { Count: > 0 } rateLimitsById)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in rateLimitsById)
            {
                if (pair.Value is JsonObject snapshot)
                {
                    AddSnapshot(ParseRateLimitSnapshot(snapshot, pair.Key), pair.Key);
                }
            }
        }

        JsonNode? rateLimitsNode = GetNodeAny(payload, "rateLimits", "rate_limits");
        if (rateLimitsNode is JsonObject singleLimit)
        {
            AddSnapshot(ParseRateLimitSnapshot(singleLimit, fallbackLimitId: null), limitIdKey: null);
        }
        else if (rateLimitsNode is JsonArray rateLimitsArray)
        {
            foreach (JsonObject snapshot in rateLimitsArray.OfType<JsonObject>())
            {
                AddSnapshot(ParseRateLimitSnapshot(snapshot, fallbackLimitId: null), limitIdKey: null);
            }
        }

        return new CodexAccountRateLimitsResult
        {
            AccountId = GetString(payload, "accountId"),
            OrdinaryUsageAllowed = GetBool(payload, "ordinaryUsageAllowed"),
            RateLimits = rateLimits,
            RateLimitsByLimitId = byLimitId,
        };
    }

    public static CodexThreadGoal ParseThreadGoal(JsonObject payload)
        => new()
        {
            ThreadId = GetString(payload, "threadId") ?? string.Empty,
            Objective = GetString(payload, "objective") ?? string.Empty,
            Status = ParseThreadGoalStatus(GetString(payload, "status")),
            TokenBudget = GetLongAny(payload, "tokenBudget"),
            TokensUsed = GetLongAny(payload, "tokensUsed") ?? 0,
            TimeUsedSeconds = GetLongAny(payload, "timeUsedSeconds") ?? 0,
            CreatedAt = ParseNullableDateTimeOffset(payload, "createdAt") ?? DateTimeOffset.UnixEpoch,
            UpdatedAt = ParseNullableDateTimeOffset(payload, "updatedAt") ?? DateTimeOffset.UnixEpoch,
        };

    public static CodexTurnRecord ParseTurnRecord(JsonObject payload)
    {
        IReadOnlyList<CodexThreadItem> items = [];
        if (payload.TryGetPropertyValue("items", out JsonNode? itemsNode) && itemsNode is JsonArray itemsArray)
        {
            items = itemsArray.OfType<JsonObject>().Select(ParseThreadItem).ToArray();
        }

        return new CodexTurnRecord
        {
            Id = GetString(payload, "id") ?? string.Empty,
            ClientTurnId = GetString(payload, "clientTurnId"),
            RootTurnId = GetString(payload, "rootTurnId"),
            ItemsView = GetString(payload, "itemsView"),
            StartedAt = ParseNullableDateTimeOffset(payload, "startedAt"),
            CompletedAt = ParseNullableDateTimeOffset(payload, "completedAt"),
            DurationMs = GetLongAny(payload, "durationMs"),
            Source = GetString(payload, "source"),
            Status = ParseTurnStatus(GetString(payload, "status")),
            Items = items,
            Error = GetObject(payload, "error") is { } error ? ParseTurnError(error) : null,
            Usage = ParseUsage(GetObject(payload, "usage")),
        };
    }

    private static CodexTurnRecord ParseTerminalTurnRecord(JsonObject payload, CodexTurnStatus statusIfMissing)
    {
        JsonObject turnPayload = GetObject(payload, "turn") ?? payload;
        CodexTurnRecord turn = ParseTurnRecord(turnPayload);
        return turnPayload.ContainsKey("status")
            ? turn
            : turn with { Status = statusIfMissing };
    }

    public static CodexTurnError ParseTurnError(JsonObject? payload)
    {
        if (payload is null)
        {
            return new CodexTurnError();
        }

        return new CodexTurnError
        {
            Message = GetString(payload, "message") ?? string.Empty,
            AdditionalDetails = GetString(payload, "additionalDetails") ?? GetString(payload, "additional_details"),
            CodexErrorInfo = GetNodeAny(payload, "codexErrorInfo", "codex_error_info")?.DeepClone(),
        };
    }

    public static CodexUsage? ParseUsage(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        JsonObject? last = GetObject(payload, "last");
        JsonObject? total = GetObject(payload, "total");
        if (last is null && total is null && HasTokenUsageFields(payload))
        {
            // The exec JSON stream reports one flat per-turn Usage object. Keep the
            // public Last/Total shape useful to callers by exposing that same
            // per-turn breakdown in both slots.
            CodexTokenUsageBreakdown flat = ParseTokenUsageBreakdown(payload);
            return new CodexUsage
            {
                Last = flat,
                ModelContextWindow = GetIntAny(payload, "modelContextWindow", "model_context_window"),
                Total = flat,
            };
        }

        return new CodexUsage
        {
            Last = ParseTokenUsageBreakdown(last),
            ModelContextWindow = GetIntAny(payload, "modelContextWindow", "model_context_window"),
            Total = ParseTokenUsageBreakdown(total),
        };
    }

    private static bool HasTokenUsageFields(JsonObject payload)
        => payload.Any(pair => pair.Key is
            "cachedInputTokens" or "cached_input_tokens"
            or "cacheWriteInputTokens" or "cache_write_input_tokens"
            or "inputTokens" or "input_tokens"
            or "outputTokens" or "output_tokens"
            or "reasoningOutputTokens" or "reasoning_output_tokens"
            or "totalTokens" or "total_tokens");

    public static CodexTokenUsageBreakdown ParseTokenUsageBreakdown(JsonObject? payload)
    {
        if (payload is null)
        {
            return new CodexTokenUsageBreakdown();
        }

        return new CodexTokenUsageBreakdown
        {
            CachedInputTokens = GetIntAny(payload, "cachedInputTokens", "cached_input_tokens") ?? 0,
            CacheWriteInputTokens = GetIntAny(payload, "cacheWriteInputTokens", "cache_write_input_tokens") ?? 0,
            InputTokens = GetIntAny(payload, "inputTokens", "input_tokens") ?? 0,
            OutputTokens = GetIntAny(payload, "outputTokens", "output_tokens") ?? 0,
            ReasoningOutputTokens = GetIntAny(payload, "reasoningOutputTokens", "reasoning_output_tokens") ?? 0,
            TotalTokens = GetIntAny(payload, "totalTokens", "total_tokens") ?? 0,
        };
    }

    public static CodexThreadItem ParseThreadItem(JsonObject payload)
    {
        string type = NormalizeItemType(GetString(payload, "type"));
        string id = GetString(payload, "id") ?? string.Empty;

        CodexThreadItem item = type switch
        {
            "toolCall" => new CodexToolCallItem(GetString(payload, "tool") ?? string.Empty) { Id = id },
            "functionCallOutput" => new CodexFunctionCallOutputItem(GetString(payload, "name") ?? string.Empty,
                GetString(payload, "namespace"), GetString(payload, "kind"), GetBool(payload, "isSteer") ?? false,
                payload["output"]?.DeepClone()) { Id = id },
            "subAgentActivity" => new CodexSubAgentActivityItem(GetString(payload, "kind") ?? string.Empty,
                GetString(payload, "agentThreadId") ?? GetString(payload, "agent_thread_id"), GetString(payload, "agentPath"),
                GetString(payload, "model"), GetString(payload, "reasoningEffort") is { } effort ? ParseReasoningEffort(effort) : null) { Id = id },
            "userMessage" => new CodexUserMessageItem
            {
                Id = id,
                Content = ParseInputItems(GetNode(payload, "content")),
            },
            "hookPrompt" => new CodexHookPromptItem
            {
                Id = id,
                Fragments = ParseHookPromptFragments(GetNode(payload, "fragments")),
            },
            "agentMessage" => new CodexAgentMessageItem
            {
                Id = id,
                MemoryCitation = ParseMemoryCitation(GetObject(payload, "memoryCitation")),
                Phase = ParseMessagePhase(GetString(payload, "phase")),
                Text = GetString(payload, "text") ?? string.Empty,
            },
            "plan" => new CodexPlanItem
            {
                Id = id,
                Text = GetString(payload, "text") ?? string.Empty,
            },
            "reasoning" => new CodexReasoningItem
            {
                Id = id,
                Content = GetStringList(payload, "content"),
                Summary = GetStringList(payload, "summary") ?? (GetString(payload, "text") is { } text ? [text] : null),
            },
            "commandExecution" => new CodexCommandExecutionItem
            {
                AggregatedOutput = GetString(payload, "aggregatedOutput") ?? GetString(payload, "aggregated_output") ?? string.Empty,
                Command = GetString(payload, "command") ?? string.Empty,
                CommandActions = ParseCommandActions(GetNode(payload, "commandActions")),
                Cwd = GetString(payload, "cwd") ?? string.Empty,
                DurationMs = GetInt(payload, "durationMs") ?? GetInt(payload, "duration_ms"),
                ExitCode = GetInt(payload, "exitCode") ?? GetInt(payload, "exit_code"),
                Id = id,
                ProcessId = GetString(payload, "processId") ?? GetString(payload, "process_id"),
                Source = ParseCommandExecutionSource(GetString(payload, "source")),
                Status = ParseCommandExecutionStatus(GetString(payload, "status")),
            },
            "fileChange" => new CodexFileChangeItem
            {
                Id = id,
                Changes = ParseFileUpdateChanges(GetNode(payload, "changes")),
                Status = ParsePatchApplyStatus(GetString(payload, "status")),
            },
            "mcpToolCall" => new CodexMcpToolCallItem
            {
                Arguments = GetNode(payload, "arguments")?.DeepClone(),
                DurationMs = GetInt(payload, "durationMs") ?? GetInt(payload, "duration_ms"),
                Error = GetObject(payload, "error") is { } toolError ? ParseMcpToolCallError(toolError) : null,
                Id = id,
                EnvironmentId = GetString(payload, "environmentId"),
                PluginId = GetString(payload, "pluginId"),
                ReadOnlyHint = GetBool(payload, "readOnlyHint"),
                McpAppResourceUri = GetString(payload, "mcpAppResourceUri"),
                Result = GetObject(payload, "result") is { } result ? ParseMcpToolCallResult(result) : null,
                Server = GetString(payload, "server") ?? string.Empty,
                Status = ParseMcpToolCallStatus(GetString(payload, "status")),
                Tool = GetString(payload, "tool") ?? string.Empty,
            },
            "dynamicToolCall" => new CodexDynamicToolCallItem
            {
                Arguments = GetNode(payload, "arguments")?.DeepClone(),
                ContentItems = ParseDynamicToolCallOutputContentItems(GetNode(payload, "contentItems")),
                DurationMs = GetInt(payload, "durationMs") ?? GetInt(payload, "duration_ms"),
                Id = id,
                Namespace = GetString(payload, "namespace"),
                Status = ParseDynamicToolCallStatus(GetString(payload, "status")),
                Success = GetBool(payload, "success"),
                Tool = GetString(payload, "tool") ?? string.Empty,
            },
            "collabAgentToolCall" => new CodexCollabAgentToolCallItem
            {
                AgentsStates = ParseCollabAgentStates(GetObject(payload, "agentsStates") ?? GetObject(payload, "agents_states")),
                Id = id,
                Model = GetString(payload, "model"),
                Prompt = GetString(payload, "prompt"),
                ReasoningEffort = ParseReasoningEffort(GetString(payload, "reasoningEffort")),
                ReceiverThreadIds = GetStringList(payload, "receiverThreadIds") ?? GetStringList(payload, "receiver_thread_ids") ?? [],
                SenderThreadId = GetString(payload, "senderThreadId") ?? GetString(payload, "sender_thread_id") ?? string.Empty,
                Status = ParseCollabAgentToolCallStatus(GetString(payload, "status")),
                Tool = ParseCollabAgentTool(GetString(payload, "tool")),
            },
            "webSearch" => new CodexWebSearchItem
            {
                Id = id,
                CallId = GetString(payload, "callId") ?? GetString(payload, "call_id"),
                Results = payload["results"]?.DeepClone() as JsonArray,
                Action = ParseWebSearchAction(GetObject(payload, "action")),
                Query = GetString(payload, "query") ?? string.Empty,
            },
            "imageView" => new CodexImageViewItem
            {
                Id = id,
                Path = GetString(payload, "path") ?? string.Empty,
            },
            "imageGeneration" => new CodexImageGenerationItem
            {
                Id = id,
                Result = GetString(payload, "result") ?? string.Empty,
                GenerationId = GetString(payload, "generationId"),
                FileId = GetString(payload, "fileId"),
                InputImages = payload["inputImages"]?.DeepClone() as JsonArray,
                ImageMetadata = payload["imageMetadata"]?.DeepClone() as JsonObject,
                SavedPathUri = GetString(payload, "savedPathUri"),
                RevisedPrompt = GetString(payload, "revisedPrompt"),
                SavedPath = GetString(payload, "savedPath"),
                Status = GetString(payload, "status") ?? string.Empty,
            },
            "enteredReviewMode" => new CodexEnteredReviewModeItem
            {
                Id = id,
                Review = GetString(payload, "review") ?? string.Empty,
            },
            "exitedReviewMode" => new CodexExitedReviewModeItem
            {
                Id = id,
                Review = GetString(payload, "review") ?? string.Empty,
            },
            "contextCompaction" => new CodexContextCompactionItem { Id = id },
            "todoList" => new CodexTodoListItem
            {
                Id = id,
                Items = ParseTodoItems(GetNode(payload, "items")),
            },
            "error" => new CodexErrorItem
            {
                Id = id,
                Severity = GetString(payload, "severity"),
                Message = GetString(payload, "message") ?? string.Empty,
            },
            _ => new CodexUnknownThreadItem(type) { Id = id, RawPayload = payload },
        };
        return item with
        {
            StartedAtMs = GetLongAny(payload, "startedAtMs"),
            CompletedAtMs = GetLongAny(payload, "completedAtMs"),
        };
    }

    public static CodexModel ParseModel(JsonObject payload)
    {
        return new CodexModel
        {
            DefaultServiceTier = GetString(payload, "defaultServiceTier"),
            DaybreakAvailability = GetString(GetObject(payload, "availableAccessPrograms"), "daybreakAvailability"),
            ModelSpecialty = GetString(payload, "modelSpecialty"),
            AvailabilityNux = ParseModelAvailabilityNux(GetObject(payload, "availabilityNux")),
            Id = GetString(payload, "id") ?? string.Empty,
            Model = GetString(payload, "model") ?? string.Empty,
            DisplayName = GetString(payload, "displayName") ?? string.Empty,
            Description = GetString(payload, "description") ?? string.Empty,
            Hidden = GetBool(payload, "hidden") ?? false,
            IsDefault = GetBool(payload, "isDefault") ?? false,
            DefaultReasoningEffort = ParseReasoningEffort(GetString(payload, "defaultReasoningEffort")),
            InputModalities = ParseInputModalities(payload),
            AdditionalSpeedTiers = GetStringList(payload, "additionalSpeedTiers") ?? [],
            SupportedReasoningEfforts = ParseReasoningEffortOptions(payload),
            SupportsPersonality = GetBool(payload, "supportsPersonality"),
            Upgrade = GetString(payload, "upgrade"),
            UpgradeInfo = ParseModelUpgradeInfo(GetObject(payload, "upgradeInfo")),
            ServiceTiers = ParseModelServiceTiers(payload),
        };
    }

    private static CodexRateLimitSnapshot ParseRateLimitSnapshot(JsonObject payload, string? fallbackLimitId)
        => new()
        {
            NormalModelSlug = GetString(payload, "normalModelSlug"),
            SpendControlReached = GetBool(payload, "spendControlReached"),
            IndividualLimit = payload["individualLimit"]?.DeepClone() as JsonObject,
            Credits = ParseCreditsSnapshot(GetObjectAny(payload, "credits")),
            LimitId = GetStringAny(payload, "limitId", "limit_id") ?? fallbackLimitId,
            LimitName = GetStringAny(payload, "limitName", "limit_name"),
            PlanType = ParsePlanType(GetStringAny(payload, "planType", "plan_type")),
            Primary = ParseRateLimitWindow(GetObjectAny(payload, "primary")),
            Secondary = ParseRateLimitWindow(GetObjectAny(payload, "secondary")),
            RateLimitReachedType = GetStringAny(payload, "rateLimitReachedType", "rate_limit_reached_type"),
        };

    private static CodexRateLimitWindow? ParseRateLimitWindow(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexRateLimitWindow
        {
            UsedPercent = Math.Clamp(GetIntAny(payload, "usedPercent", "used_percent") ?? 0, 0, 100),
            ResetsAt = ParseNullableDateTimeOffset(payload, "resetsAt", "resets_at"),
            WindowDurationMinutes = GetLongAny(
                payload,
                "windowDurationMins",
                "windowDurationMinutes",
                "window_duration_mins",
                "window_duration_minutes",
                "window_minutes"),
        };
    }

    private static CodexCreditsSnapshot? ParseCreditsSnapshot(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexCreditsSnapshot
        {
            Balance = GetDoubleAny(payload, "balance"),
            HasCredits = GetBoolAny(payload, "hasCredits", "has_credits"),
            Unlimited = GetBoolAny(payload, "unlimited"),
        };
    }

    private static void AddThreadOptions(
        JsonObject payload,
        CodexThreadOptions? options,
        bool includeSessionStartSource,
        bool includeThreadSource,
        bool includePersonality,
        bool includeServiceName,
        bool includeHistorySelection)
    {
        if (options is null)
        {
            return;
        }

        ValidateThreadSandboxConfiguration(options);
        JsonObject config = BuildThreadConfigPayload(options);
        if (config.Count > 0)
        {
            payload["config"] = config;
        }

        if (!string.IsNullOrWhiteSpace(options.BaseInstructions))
        {
            payload["baseInstructions"] = options.BaseInstructions;
        }

        if (!string.IsNullOrWhiteSpace(options.DeveloperInstructions))
        {
            payload["developerInstructions"] = options.DeveloperInstructions;
        }

        if (options.Ephemeral.HasValue)
        {
            payload["ephemeral"] = options.Ephemeral.Value;
        }

        if (!string.IsNullOrWhiteSpace(options.Model))
        {
            payload["model"] = options.Model;
        }

        if (!string.IsNullOrWhiteSpace(options.ModelProvider))
        {
            payload["modelProvider"] = options.ModelProvider;
        }

        if (includePersonality && options.Personality is not null)
        {
            payload["personality"] = MapPersonality(options.Personality.Value);
        }

        if (options.Sandbox is not null)
        {
            payload["sandbox"] = BuildThreadSandboxMode(options.Sandbox);
        }

        if (options.HasServiceTier)
        {
            payload["serviceTier"] = options.ServiceTier is { } tier ? MapServiceTier(tier) : null;
        }

        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
        {
            payload["cwd"] = options.WorkingDirectory;
        }

        if (includeServiceName && !string.IsNullOrWhiteSpace(options.ServiceName))
        {
            payload["serviceName"] = options.ServiceName;
        }

        if (includeSessionStartSource && options.SessionStartSource is not null)
        {
            payload["sessionStartSource"] = MapThreadStartSource(options.SessionStartSource.Value);
        }

        if (includeThreadSource && options.ThreadSource is not null)
        {
            payload["threadSource"] = MapThreadSource(options.ThreadSource.Value);
        }

        if (includeHistorySelection && options.IncludeTurns.HasValue)
        {
            payload["excludeTurns"] = !options.IncludeTurns.Value;
        }

        if (options.ApprovalPolicy is not null) payload["approvalPolicy"] = BuildApprovalPolicyPayload(options.ApprovalPolicy);
        if (options.ApprovalsReviewer is not null) payload["approvalsReviewer"] = MapApprovalsReviewer(options.ApprovalsReviewer.Value);
    }

    private static JsonObject BuildThreadConfigPayload(CodexThreadOptions options)
    {
        JsonObject config = BuildConfigPayload(options.Config);

        if (options.ModelReasoningEffort is not null)
        {
            config["model_reasoning_effort"] = MapReasoningEffort(options.ModelReasoningEffort.Value);
        }

        bool? networkAccessEnabled = options.NetworkAccessEnabled ?? GetThreadSandboxNetworkAccess(options.Sandbox);
        JsonObject? workspaceWrite = null;
        if (options.Sandbox is CodexWorkspaceWriteSandboxPolicy || networkAccessEnabled.HasValue || options.AdditionalDirectories is { Count: > 0 })
        {
            workspaceWrite = config["sandbox_workspace_write"] as JsonObject ?? new JsonObject();
            config["sandbox_workspace_write"] = workspaceWrite;
        }

        if (networkAccessEnabled.HasValue)
        {
            workspaceWrite!["network_access"] = networkAccessEnabled.Value;
        }

        if (options.AdditionalDirectories is { Count: > 0 })
        {
            workspaceWrite!["writable_roots"] = new JsonArray(options.AdditionalDirectories.Select(value => JsonValue.Create(value)).ToArray());
        }

        if (options.Sandbox is CodexWorkspaceWriteSandboxPolicy workspacePolicy)
        {
            workspaceWrite!["exclude_slash_tmp"] = workspacePolicy.ExcludeSlashTmp;
            workspaceWrite!["exclude_tmpdir_env_var"] = workspacePolicy.ExcludeTmpdirEnvVar;
            if (options.AdditionalDirectories is not { Count: > 0 } && workspacePolicy.WritableRoots.Count > 0)
            {
                workspaceWrite["writable_roots"] = new JsonArray(workspacePolicy.WritableRoots.Select(value => JsonValue.Create(value)).ToArray());
            }
        }

        if (options.WebSearchMode is not null)
        {
            config["web_search"] = MapWebSearchMode(options.WebSearchMode.Value);
        }
        else if (options.WebSearchEnabled.HasValue)
        {
            config["web_search"] = options.WebSearchEnabled.Value ? "live" : "disabled";
        }

        return config;
    }

    private static void ValidateThreadSandboxConfiguration(CodexThreadOptions options)
    {
        if (options.Sandbox is CodexReadOnlySandboxPolicy readOnly
            && (readOnly.NetworkAccess || options.AdditionalDirectories is { Count: > 0 }))
        {
            throw new NotSupportedException(
                "Thread-level app-server v2 read-only sandbox cannot represent network access or writable roots.");
        }

        if (options.Sandbox is CodexDangerFullAccessSandboxPolicy
            && options.AdditionalDirectories is { Count: > 0 })
        {
            throw new NotSupportedException(
                "Thread-level app-server v2 danger-full-access sandbox cannot represent additional writable roots.");
        }

        if (options.NetworkAccessEnabled.HasValue
            && options.Sandbox is not null
            && options.Sandbox is not CodexWorkspaceWriteSandboxPolicy)
        {
            throw new NotSupportedException(
                "Thread-level app-server v2 network access configuration is supported only for workspace-write sandbox mode.");
        }
    }

    private static JsonObject BuildTurnOptionsPayload(CodexTurnOptions? options)
    {
        JsonObject payload = new();
        if (options is null)
        {
            return payload;
        }

        if (options.ApprovalPolicy is not null)
        {
            payload["approvalPolicy"] = BuildApprovalPolicyPayload(options.ApprovalPolicy);
        }

        if (options.ApprovalsReviewer is not null)
        {
            payload["approvalsReviewer"] = MapApprovalsReviewer(options.ApprovalsReviewer.Value);
        }

        if (options.Effort is not null)
        {
            payload["effort"] = MapReasoningEffort(options.Effort.Value);
        }

        if (!string.IsNullOrWhiteSpace(options.Model))
        {
            payload["model"] = options.Model;
        }

        AddSubmissionMetadata(payload, options.ClientUserMessageId, options.ClientMetadata, options.ClientMetadataPatch, options.AdditionalContext);

        if (options.ParentTurnId is not null)
        {
            payload["parentTurnId"] = options.ParentTurnId;
        }

        if (options.RootTurnId is not null)
        {
            payload["rootTurnId"] = options.RootTurnId;
        }

        if (options.DisabledPluginIds is not null)
        {
            payload["disabledPluginIds"] = new JsonArray(options.DisabledPluginIds.Select(id => JsonValue.Create(id)).ToArray());
        }

        if (options.OutputSchema is not null)
        {
            payload["outputSchema"] = options.OutputSchema.DeepClone();
        }

        if (options.Personality is not null)
        {
            payload["personality"] = MapPersonality(options.Personality.Value);
        }

        if (options.SandboxPolicy is not null)
        {
            payload["sandboxPolicy"] = BuildSandboxPolicyPayload(options.SandboxPolicy);
        }

        if (options.HasServiceTier)
        {
            payload["serviceTier"] = options.ServiceTier is { } tier ? MapServiceTier(tier) : null;
        }

        if (options.ServiceTierForTurn is not null)
        {
            payload["serviceTierForTurn"] = MapServiceTierForTurn(options.ServiceTierForTurn.Value);
        }

        if (options.Summary is not null)
        {
            payload["summary"] = MapReasoningSummary(options.Summary.Value);
        }

        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
        {
            payload["cwd"] = options.WorkingDirectory;
        }

        string? turnTrigger = string.IsNullOrWhiteSpace(options.TurnTrigger) ? options.Source : options.TurnTrigger;
        if (!string.IsNullOrWhiteSpace(turnTrigger)) payload["turnTrigger"] = turnTrigger;
        if (options.CyberAccessProgram is not null) payload["cyberAccessProgram"] = MapCyberAccessProgram(options.CyberAccessProgram.Value);
        return payload;
    }

    private static JsonNode BuildApprovalPolicyPayload(CodexApprovalPolicy policy)
    {
        return policy switch
        {
            CodexApprovalModePolicy { Mode: CodexApprovalMode.OnFailure } => throw new NotSupportedException(
                "The app-server v2 protocol no longer supports the on-failure approval mode."),
            CodexApprovalModePolicy modePolicy => JsonValue.Create(MapApprovalMode(modePolicy.Mode))!,
            CodexGranularApprovalPolicy granularPolicy => new JsonObject
            {
                ["granular"] = new JsonObject
                {
                    ["mcp_elicitations"] = granularPolicy.Granular.McpElicitations,
                    ["request_permissions"] = granularPolicy.Granular.RequestPermissions,
                    ["rules"] = granularPolicy.Granular.Rules,
                    ["sandbox_approval"] = granularPolicy.Granular.SandboxApproval,
                    ["skill_approval"] = granularPolicy.Granular.SkillApproval,
                },
            },
            _ => throw new NotSupportedException($"Approval policy type '{policy.GetType().Name}' is not supported by the app-server v2 protocol."),
        };
    }

    private static string BuildThreadSandboxMode(CodexSandboxPolicy policy)
        => policy switch
        {
            CodexDangerFullAccessSandboxPolicy => "danger-full-access",
            CodexReadOnlySandboxPolicy readOnly when readOnly.Access is CodexFullAccessReadOnlyAccess => "read-only",
            CodexWorkspaceWriteSandboxPolicy workspaceWrite
                when workspaceWrite.ReadOnlyAccess is CodexFullAccessReadOnlyAccess => "workspace-write",
            CodexReadOnlySandboxPolicy => throw new NotSupportedException(
                "Thread-level app-server v2 sandbox mode cannot represent restricted read-only roots."),
            CodexWorkspaceWriteSandboxPolicy => throw new NotSupportedException(
                "Thread-level app-server v2 sandbox mode cannot represent custom workspace write roots or restrictions."),
            CodexExternalSandboxPolicy => throw new NotSupportedException(
                "Thread-level app-server v2 sandbox mode does not support external sandbox policies."),
            _ => throw new NotSupportedException($"Sandbox policy type '{policy.GetType().Name}' is not supported by the app-server v2 protocol."),
        };

    private static bool? GetThreadSandboxNetworkAccess(CodexSandboxPolicy? policy)
        => policy switch
        {
            CodexWorkspaceWriteSandboxPolicy workspaceWrite => workspaceWrite.NetworkAccess,
            _ => null,
        };

    private static JsonNode BuildSandboxPolicyPayload(CodexSandboxPolicy policy)
    {
        return policy switch
        {
            CodexDangerFullAccessSandboxPolicy => new JsonObject { ["type"] = "dangerFullAccess" },
            CodexReadOnlySandboxPolicy readOnly when readOnly.Access is CodexFullAccessReadOnlyAccess => new JsonObject
            {
                ["type"] = "readOnly",
                ["networkAccess"] = readOnly.NetworkAccess,
            },
            CodexReadOnlySandboxPolicy => throw new NotSupportedException(
                "turn/start sandboxPolicy cannot represent restricted read-only roots."),
            CodexExternalSandboxPolicy external => new JsonObject
            {
                ["type"] = "externalSandbox",
                ["networkAccess"] = MapNetworkAccess(external.NetworkAccess),
            },
            CodexWorkspaceWriteSandboxPolicy workspaceWrite when workspaceWrite.ReadOnlyAccess is CodexFullAccessReadOnlyAccess => new JsonObject
            {
                ["type"] = "workspaceWrite",
                ["excludeSlashTmp"] = workspaceWrite.ExcludeSlashTmp,
                ["excludeTmpdirEnvVar"] = workspaceWrite.ExcludeTmpdirEnvVar,
                ["networkAccess"] = workspaceWrite.NetworkAccess,
                ["writableRoots"] = new JsonArray(workspaceWrite.WritableRoots.Select(value => JsonValue.Create(value)).ToArray()),
            },
            CodexWorkspaceWriteSandboxPolicy => throw new NotSupportedException(
                "turn/start sandboxPolicy cannot represent restricted read-only roots alongside workspace-write access."),
            _ => throw new NotSupportedException($"Sandbox policy type '{policy.GetType().Name}' is not supported by the app-server v2 protocol."),
        };
    }

    private static JsonNode? ToJsonNode(CodexConfigValue value)
    {
        return value switch
        {
            CodexConfigStringValue stringValue => JsonValue.Create(stringValue.Value),
            CodexConfigNumberValue numberValue => JsonValue.Create(numberValue.Value),
            CodexConfigBooleanValue booleanValue => JsonValue.Create(booleanValue.Value),
            CodexConfigArrayValue arrayValue => new JsonArray(arrayValue.Items.Select(ToJsonNode).ToArray()),
            CodexConfigObject objectValue => BuildConfigPayload(objectValue),
            _ => null,
        };
    }

    private static IReadOnlyList<string>? GetStringList(JsonObject? payload, string name)
    {
        JsonNode? node = GetNode(payload, name);
        if (node is not JsonArray array)
        {
            return null;
        }

        return array.Select(item => item?.GetValue<string>()).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).ToArray();
    }

    private static IReadOnlyList<CodexTurnPlanStep> ParseTurnPlanSteps(JsonObject payload)
    {
        JsonNode? planNode = GetNode(payload, "plan");
        if (planNode is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonObject>()
            .Select(step => new CodexTurnPlanStep
            {
                Step = GetString(step, "step") ?? string.Empty,
                Status = ParseTurnPlanStepStatus(GetString(step, "status")),
            })
            .ToArray();
    }

    private static IReadOnlyList<CodexModelServiceTier> ParseModelServiceTiers(JsonObject payload)
    {
        JsonNode? serviceTiersNode = GetNode(payload, "serviceTiers");
        if (serviceTiersNode is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonObject>()
            .Select(serviceTier => new CodexModelServiceTier
            {
                Id = GetString(serviceTier, "id") ?? string.Empty,
                Name = GetString(serviceTier, "name") ?? string.Empty,
                Description = GetString(serviceTier, "description") ?? string.Empty,
            })
            .ToArray();
    }

    private static CodexModelAvailabilityNux? ParseModelAvailabilityNux(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexModelAvailabilityNux
        {
            Message = GetString(payload, "message") ?? string.Empty,
        };
    }

    private static IReadOnlyList<CodexInputModality>? ParseInputModalities(JsonObject payload)
    {
        JsonNode? modalitiesNode = GetNode(payload, "inputModalities");
        if (modalitiesNode is not JsonArray array)
        {
            return null;
        }

        List<CodexInputModality> result = [];
        foreach (JsonNode? item in array)
        {
            string? value = item?.GetValue<string>();
            if (TryParseInputModality(value, out CodexInputModality modality))
            {
                result.Add(modality);
            }
        }

        return result;
    }

    private static IReadOnlyList<CodexReasoningEffortOption> ParseReasoningEffortOptions(JsonObject payload)
    {
        JsonNode? optionsNode = GetNode(payload, "supportedReasoningEfforts");
        if (optionsNode is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonObject>()
            .Select(option => new CodexReasoningEffortOption
            {
                Description = GetString(option, "description") ?? string.Empty,
                ReasoningEffort = ParseReasoningEffort(GetString(option, "reasoningEffort")),
            })
            .ToArray();
    }

    private static CodexModelUpgradeInfo? ParseModelUpgradeInfo(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexModelUpgradeInfo
        {
            MigrationMarkdown = GetString(payload, "migrationMarkdown"),
            Model = GetString(payload, "model") ?? string.Empty,
            ModelLink = GetString(payload, "modelLink"),
            UpgradeCopy = GetString(payload, "upgradeCopy"),
        };
    }

    private static CodexMemoryCitation? ParseMemoryCitation(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        IReadOnlyList<CodexMemoryCitationEntry> entries = [];
        JsonNode? entriesNode = GetNode(payload, "entries");
        if (entriesNode is JsonArray entriesArray)
        {
            entries = entriesArray.OfType<JsonObject>().Select(ParseMemoryCitationEntry).ToArray();
        }

        return new CodexMemoryCitation
        {
            Entries = entries,
            ThreadIds = GetStringList(payload, "threadIds") ?? [],
        };
    }

    private static CodexMemoryCitationEntry ParseMemoryCitationEntry(JsonObject payload)
        => new()
        {
            LineEnd = GetInt(payload, "lineEnd") ?? 0,
            LineStart = GetInt(payload, "lineStart") ?? 0,
            Note = GetString(payload, "note") ?? string.Empty,
            Path = GetString(payload, "path") ?? string.Empty,
        };

    private static CodexHookPromptFragment ParseHookPromptFragment(JsonObject payload)
        => new()
        {
            HookRunId = GetString(payload, "hookRunId") ?? string.Empty,
            Text = GetString(payload, "text") ?? string.Empty,
        };

    private static CodexFileUpdateChange ParseFileUpdateChange(JsonObject payload)
        => new()
        {
            Diff = GetString(payload, "diff") ?? string.Empty,
            PathUri = GetString(payload, "pathUri"),
            MovePath = GetString(GetObject(payload, "kind"), "move_path"),
            MovePathUri = GetString(GetObject(payload, "kind"), "movePathUri"),
            Kind = ParsePatchChangeKind(GetNode(payload, "kind")),
            Path = GetString(payload, "path") ?? string.Empty,
        };

    private static CodexPatchChangeKind ParsePatchChangeKind(JsonNode? node)
    {
        string? type = null;
        if (node is JsonObject payload)
        {
            type = GetString(payload, "type") ?? GetString(payload, "kind");
        }
        else if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            type = text;
        }

        return type switch
        {
            "add" => CodexPatchChangeKind.Add,
            "delete" => CodexPatchChangeKind.Delete,
            "update" => CodexPatchChangeKind.Update,
            _ => CodexPatchChangeKind.Update,
        };
    }

    private static CodexCommandAction ParseCommandAction(JsonObject payload)
    {
        string type = NormalizeCommandActionType(GetString(payload, "type"));
        return type switch
        {
            "read" => new CodexReadCommandAction
            {
                Command = GetString(payload, "command") ?? string.Empty,
                Name = GetString(payload, "name") ?? string.Empty,
                Path = GetString(payload, "path") ?? string.Empty,
            },
            "listFiles" => new CodexListFilesCommandAction
            {
                Command = GetString(payload, "command") ?? string.Empty,
                Path = GetString(payload, "path"),
            },
            "search" => new CodexSearchCommandAction
            {
                Command = GetString(payload, "command") ?? string.Empty,
                Path = GetString(payload, "path"),
                Query = GetString(payload, "query"),
            },
            _ => new CodexUnknownCommandAction
            {
                Command = GetString(payload, "command") ?? string.Empty,
            },
        };
    }

    private static string NormalizeCommandActionType(string? value)
        => value switch
        {
            "list_files" => "listFiles",
            "read" => "read",
            "search" => "search",
            "unknown" => "unknown",
            null or "" => "unknown",
            _ => value,
        };

    private static CodexWebSearchAction? ParseWebSearchAction(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        string type = NormalizeWebSearchActionType(GetString(payload, "type"));
        return type switch
        {
            "search" => new CodexSearchWebSearchAction
            {
                Queries = GetStringList(payload, "queries"),
                Query = GetString(payload, "query"),
            },
            "openPage" => new CodexOpenPageWebSearchAction
            {
                Url = GetString(payload, "url"),
            },
            "findInPage" => new CodexFindInPageWebSearchAction
            {
                Pattern = GetString(payload, "pattern"),
                Url = GetString(payload, "url"),
            },
            _ => new CodexOtherWebSearchAction(),
        };
    }

    private static string NormalizeWebSearchActionType(string? value)
        => value switch
        {
            "open_page" => "openPage",
            "find_in_page" => "findInPage",
            "search" => "search",
            "other" => "other",
            null or "" => "other",
            _ => value,
        };

    private static CodexDynamicToolCallOutputContentItem ParseDynamicToolCallOutputContentItem(JsonObject payload)
    {
        string type = NormalizeDynamicToolCallOutputContentItemType(GetString(payload, "type"));
        return type switch
        {
            "inputText" => new CodexInputTextDynamicToolCallOutputContentItem
            {
                Text = GetString(payload, "text") ?? string.Empty,
            },
            "inputImage" => new CodexInputImageDynamicToolCallOutputContentItem
            {
                ImageUrl = GetString(payload, "imageUrl") ?? string.Empty,
            },
            _ => new CodexInputTextDynamicToolCallOutputContentItem
            {
                Text = GetString(payload, "text") ?? string.Empty,
            },
        };
    }

    private static string NormalizeDynamicToolCallOutputContentItemType(string? value)
        => value switch
        {
            "input_text" => "inputText",
            "input_image" => "inputImage",
            "inputText" => "inputText",
            "inputImage" => "inputImage",
            null or "" => "inputText",
            _ => value,
        };

    private static CodexInputItem ParseInputItem(JsonObject payload)
    {
        string type = NormalizeInputType(GetString(payload, "type"));
        return type switch
        {
            "text" => new CodexTextInput
            {
                Text = GetString(payload, "text") ?? string.Empty,
            },
            "image" => new CodexImageInput
            {
                FileId = GetString(payload, "fileId"),
                Detail = GetString(payload, "detail"),
                Url = GetString(payload, "url") ?? string.Empty,
            },
            "localImage" => new CodexLocalImageInput
            {
                Detail = GetString(payload, "detail"),
                Path = GetString(payload, "path") ?? string.Empty,
            },
            "skill" => new CodexSkillInput
            {
                Name = GetString(payload, "name") ?? string.Empty,
                Path = GetString(payload, "path") ?? string.Empty,
            },
            "mention" => new CodexMentionInput
            {
                Name = GetString(payload, "name") ?? string.Empty,
                Path = GetString(payload, "path") ?? string.Empty,
            },
            "externalMessage" => new CodexExternalMessageInput
            {
                Kind = GetString(payload, "kind"),
                Retain = GetBool(payload, "retain") ?? false,
                ToolName = GetString(payload, "toolName") ?? string.Empty,
                Namespace = GetString(payload, "namespace") ?? string.Empty,
                Content = GetString(payload, "content") ?? string.Empty,
            },
            _ => new CodexUnknownInputItem(type) { RawPayload = payload },
        };
    }

    private static string NormalizeInputType(string? value)
        => value switch
        {
            "local_image" => "localImage",
            "localImage" => "localImage",
            "text" => "text",
            "image" => "image",
            "skill" => "skill",
            "mention" => "mention",
            "externalMessage" or "external_message" => "externalMessage",
            null or "" => "unknown",
            _ => value,
        };

    private static CodexCollabAgentState ParseCollabAgentState(JsonObject payload)
        => new()
        {
            Message = GetString(payload, "message"),
            Status = ParseCollabAgentStatus(GetString(payload, "status")),
        };

    private static CodexCollabAgentStatus ParseCollabAgentStatus(string? value)
        => value switch
        {
            "pendingInit" => CodexCollabAgentStatus.PendingInit,
            "running" => CodexCollabAgentStatus.Running,
            "interrupted" => CodexCollabAgentStatus.Interrupted,
            "completed" => CodexCollabAgentStatus.Completed,
            "errored" => CodexCollabAgentStatus.Errored,
            "shutdown" => CodexCollabAgentStatus.Shutdown,
            "notFound" => CodexCollabAgentStatus.NotFound,
            _ => CodexCollabAgentStatus.PendingInit,
        };

    private static CodexCollabAgentTool ParseCollabAgentTool(string? value)
        => value switch
        {
            "spawnAgent" or "spawn_agent" => CodexCollabAgentTool.SpawnAgent,
            "sendMessage" or "send_message" => CodexCollabAgentTool.SendMessage,
            "followupTask" or "followup_task" => CodexCollabAgentTool.FollowupTask,
            "interruptAgent" or "interrupt_agent" => CodexCollabAgentTool.InterruptAgent,
            "listAgents" or "list_agents" => CodexCollabAgentTool.ListAgents,
            "sendInput" or "send_input" => CodexCollabAgentTool.SendInput,
            "resumeAgent" => CodexCollabAgentTool.ResumeAgent,
            "wait" => CodexCollabAgentTool.Wait,
            "closeAgent" or "close_agent" => CodexCollabAgentTool.CloseAgent,
            _ => CodexCollabAgentTool.SpawnAgent,
        };

    private static CodexTodoItem ParseTodoItem(JsonObject payload)
        => new()
        {
            Completed = GetBool(payload, "completed") ?? false,
            Text = GetString(payload, "text") ?? string.Empty,
        };

    private static CodexMcpToolCallError ParseMcpToolCallError(JsonObject? payload)
        => new()
        {
            Message = GetString(payload, "message") ?? string.Empty,
        };

    private static CodexMcpToolCallResult ParseMcpToolCallResult(JsonObject? payload)
    {
        if (payload is null)
        {
            return new CodexMcpToolCallResult();
        }

        IReadOnlyList<JsonNode> content = [];
        JsonNode? contentNode = GetNode(payload, "content");
        if (contentNode is JsonArray contentArray)
        {
            content = contentArray.Where(node => node is not null).Select(node => node!.DeepClone()).ToArray();
        }

        return new CodexMcpToolCallResult
        {
            Content = content,
            Meta = GetNode(payload, "_meta")?.DeepClone(),
            StructuredContent = GetNodeAny(payload, "structuredContent", "structured_content")?.DeepClone(),
        };
    }

    private static CodexAccount? ParseAccount(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        string type = GetString(payload, "type") ?? string.Empty;
        return new CodexAccount
        {
            Type = type,
            AuthMode = ParseAccountTypeAsAuthMode(type),
            WorkspaceName = GetString(payload, "workspaceName"),
            UsesCodexManagedCredentials = GetBool(payload, "usesCodexManagedCredentials"),
            Email = GetString(payload, "email"),
            PlanType = ParsePlanType(GetString(payload, "planType")),
            RawPayload = payload.DeepClone().AsObject(),
        };
    }

    private static CodexCommandExecutionSource? ParseCommandExecutionSource(string? value)
        => value switch
        {
            "agent" => CodexCommandExecutionSource.Agent,
            "userShell" => CodexCommandExecutionSource.UserShell,
            "unifiedExecStartup" => CodexCommandExecutionSource.UnifiedExecStartup,
            "unifiedExecInteraction" => CodexCommandExecutionSource.UnifiedExecInteraction,
            _ => null,
        };

    private static IReadOnlyList<CodexInputItem> ParseInputItems(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array.OfType<JsonObject>().Select(ParseInputItem).ToArray();
    }

    private static IReadOnlyList<CodexHookPromptFragment> ParseHookPromptFragments(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array.OfType<JsonObject>().Select(ParseHookPromptFragment).ToArray();
    }

    private static IReadOnlyList<CodexCommandAction> ParseCommandActions(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array.OfType<JsonObject>().Select(ParseCommandAction).ToArray();
    }

    private static IReadOnlyList<CodexFileUpdateChange> ParseFileUpdateChanges(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array.OfType<JsonObject>().Select(ParseFileUpdateChange).ToArray();
    }

    private static IReadOnlyList<CodexDynamicToolCallOutputContentItem>? ParseDynamicToolCallOutputContentItems(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        return array.OfType<JsonObject>().Select(ParseDynamicToolCallOutputContentItem).ToArray();
    }

    private static IReadOnlyDictionary<string, CodexCollabAgentState> ParseCollabAgentStates(JsonObject? payload)
    {
        Dictionary<string, CodexCollabAgentState> result = new(StringComparer.Ordinal);
        if (payload is null)
        {
            return result;
        }

        foreach (KeyValuePair<string, JsonNode?> pair in payload)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value is JsonObject state)
            {
                result[pair.Key] = ParseCollabAgentState(state);
            }
        }

        return result;
    }

    private static IReadOnlyList<CodexTodoItem> ParseTodoItems(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array.OfType<JsonObject>().Select(ParseTodoItem).ToArray();
    }

    private static CodexCommandExecutionStatus ParseCommandExecutionStatus(string? value)
        => value switch
        {
            "inProgress" or "in_progress" => CodexCommandExecutionStatus.InProgress,
            "completed" => CodexCommandExecutionStatus.Completed,
            "failed" => CodexCommandExecutionStatus.Failed,
            "declined" => CodexCommandExecutionStatus.Declined,
            _ => CodexCommandExecutionStatus.InProgress,
        };

    private static CodexPatchApplyStatus ParsePatchApplyStatus(string? value)
        => value switch
        {
            "inProgress" or "in_progress" => CodexPatchApplyStatus.InProgress,
            "completed" => CodexPatchApplyStatus.Completed,
            "failed" => CodexPatchApplyStatus.Failed,
            "declined" => CodexPatchApplyStatus.Declined,
            _ => CodexPatchApplyStatus.InProgress,
        };

    private static CodexMcpToolCallStatus ParseMcpToolCallStatus(string? value)
        => value switch
        {
            "inProgress" or "in_progress" => CodexMcpToolCallStatus.InProgress,
            "completed" => CodexMcpToolCallStatus.Completed,
            "failed" => CodexMcpToolCallStatus.Failed,
            _ => CodexMcpToolCallStatus.InProgress,
        };

    private static CodexDynamicToolCallStatus ParseDynamicToolCallStatus(string? value)
        => value switch
        {
            "inProgress" or "in_progress" => CodexDynamicToolCallStatus.InProgress,
            "completed" => CodexDynamicToolCallStatus.Completed,
            "failed" => CodexDynamicToolCallStatus.Failed,
            _ => CodexDynamicToolCallStatus.InProgress,
        };

    private static CodexCollabAgentToolCallStatus ParseCollabAgentToolCallStatus(string? value)
        => value switch
        {
            "inProgress" or "in_progress" => CodexCollabAgentToolCallStatus.InProgress,
            "completed" => CodexCollabAgentToolCallStatus.Completed,
            "failed" => CodexCollabAgentToolCallStatus.Failed,
            "interrupted" => CodexCollabAgentToolCallStatus.Interrupted,
            _ => CodexCollabAgentToolCallStatus.InProgress,
        };

    private static CodexThreadStatus ParseThreadStatus(JsonObject? payload)
    {
        string? type = GetString(payload, "type");
        return type switch
        {
            "idle" => new CodexIdleThreadStatus(),
            "active" => new CodexActiveThreadStatus(),
            "systemError" => new CodexSystemErrorThreadStatus(),
            _ => new CodexNotLoadedThreadStatus(),
        };
    }

    private static CodexTurnStatus ParseTurnStatus(string? value)
        => value switch
        {
            "completed" => CodexTurnStatus.Completed,
            "interrupted" => CodexTurnStatus.Interrupted,
            "failed" => CodexTurnStatus.Failed,
            "inProgress" => CodexTurnStatus.InProgress,
            _ => CodexTurnStatus.InProgress,
        };

    private static CodexTurnPlanStepStatus ParseTurnPlanStepStatus(string? value)
        => value switch
        {
            "completed" => CodexTurnPlanStepStatus.Completed,
            "inProgress" or "in_progress" => CodexTurnPlanStepStatus.InProgress,
            _ => CodexTurnPlanStepStatus.Pending,
        };

    private static CodexReasoningEffort ParseReasoningEffort(string? value)
        => value switch
        {
            "none" => CodexReasoningEffort.None,
            "minimal" => CodexReasoningEffort.Minimal,
            "low" => CodexReasoningEffort.Low,
            "medium" => CodexReasoningEffort.Medium,
            "high" => CodexReasoningEffort.High,
            "xhigh" => CodexReasoningEffort.XHigh,
            "max" => CodexReasoningEffort.Max,
            "persistent" => CodexReasoningEffort.Persistent,
            "ultra" => CodexReasoningEffort.Ultra,
            _ => CodexReasoningEffort.Medium,
        };

    private static bool TryParseInputModality(string? value, out CodexInputModality modality)
    {
        switch (value)
        {
            case "text":
                modality = CodexInputModality.Text;
                return true;
            case "image":
                modality = CodexInputModality.Image;
                return true;
            default:
                modality = default;
                return false;
        }
    }

    private static CodexMessagePhase? ParseMessagePhase(string? value)
        => value switch
        {
            "commentary" => CodexMessagePhase.Commentary,
            "partialAnswer" or "partial_answer" => CodexMessagePhase.PartialAnswer,
            "finalAnswer" => CodexMessagePhase.FinalAnswer,
            "final_answer" => CodexMessagePhase.FinalAnswer,
            _ => null,
        };

    private static string NormalizeItemType(string? value)
        => value switch
        {
            "agent_message" => "agentMessage",
            "tool_call" => "toolCall",
            "collab_tool_call" => "collabAgentToolCall",
            "sub_agent_activity" => "subAgentActivity",
            "function_call_output" => "functionCallOutput",
            "command_execution" => "commandExecution",
            "file_change" => "fileChange",
            "mcp_tool_call" => "mcpToolCall",
            "dynamic_tool_call" => "dynamicToolCall",
            "collab_agent_tool_call" => "collabAgentToolCall",
            "web_search" => "webSearch",
            "hook_prompt" => "hookPrompt",
            "image_view" => "imageView",
            "image_generation" => "imageGeneration",
            "entered_review_mode" => "enteredReviewMode",
            "exited_review_mode" => "exitedReviewMode",
            "todo_list" => "todoList",
            "context_compaction" => "contextCompaction",
            "user_message" => "userMessage",
            null or "" => "unknown",
            _ => value,
        };

    private static string MapApprovalsReviewer(CodexApprovalsReviewer reviewer)
        => reviewer == CodexApprovalsReviewer.GuardianSubAgent ? "guardian_subagent" : "user";

    private static string MapApprovalMode(CodexApprovalMode mode)
        => mode switch
        {
            CodexApprovalMode.Never => "never",
            CodexApprovalMode.OnRequest => "on-request",
            CodexApprovalMode.OnFailure => "on-failure",
            CodexApprovalMode.Untrusted => "untrusted",
            _ => "on-request",
        };

    private static string MapPersonality(CodexPersonality personality)
        => personality switch
        {
            CodexPersonality.Friendly => "friendly",
            CodexPersonality.Pragmatic => "pragmatic",
            _ => "none",
        };

    private static string MapReasoningSummary(CodexReasoningSummary summary)
        => summary switch
        {
            CodexReasoningSummary.Auto => "auto",
            CodexReasoningSummary.Concise => "concise",
            CodexReasoningSummary.Detailed => "detailed",
            _ => "none",
        };

    private static string MapServiceTier(CodexServiceTier serviceTier)
        => serviceTier switch
        {
            CodexServiceTier.Default => "default",
            CodexServiceTier.Fast => "priority",
            CodexServiceTier.Flex => "flex",
            _ => throw new NotSupportedException($"Service tier '{serviceTier}' is not supported by the app-server v2 protocol."),
        };

    private static string MapServiceTierForTurn(CodexServiceTier serviceTier)
        => serviceTier switch
        {
            CodexServiceTier.Default => "default",
            CodexServiceTier.Fast => "priority",
            CodexServiceTier.Flex => "flex",
            _ => "default",
        };

    private static string MapCyberAccessProgram(CodexCyberAccessProgram program)
        => program switch
        {
            CodexCyberAccessProgram.Standard => "standard",
            CodexCyberAccessProgram.DaybreakBlue => "daybreakBlue",
            CodexCyberAccessProgram.DaybreakRed => "daybreakRed",
            _ => "standard",
        };

    private static string MapNetworkAccess(CodexNetworkAccess networkAccess)
        => networkAccess == CodexNetworkAccess.Enabled ? "enabled" : "restricted";

    internal static string MapReasoningEffort(CodexReasoningEffort effort)
        => effort switch
        {
            CodexReasoningEffort.None => "none",
            CodexReasoningEffort.Minimal => "minimal",
            CodexReasoningEffort.Low => "low",
            CodexReasoningEffort.Medium => "medium",
            CodexReasoningEffort.High => "high",
            CodexReasoningEffort.XHigh => "xhigh",
            CodexReasoningEffort.Max => "max",
            CodexReasoningEffort.Persistent => "persistent",
            CodexReasoningEffort.Ultra => "ultra",
            _ => "medium",
        };

    private static string MapWebSearchMode(CodexWebSearchMode mode)
        => mode switch
        {
            CodexWebSearchMode.Live => "live",
            CodexWebSearchMode.Cached => "cached",
            CodexWebSearchMode.Indexed => "indexed",
            _ => "disabled",
        };

    private static string MapThreadSourceKind(CodexThreadSourceKind sourceKind)
        => sourceKind switch
        {
            CodexThreadSourceKind.Cli => "cli",
            CodexThreadSourceKind.Vscode => "vscode",
            CodexThreadSourceKind.Exec => "exec",
            CodexThreadSourceKind.AppServer => "appServer",
            CodexThreadSourceKind.SubAgent => "subAgent",
            CodexThreadSourceKind.SubAgentReview => "subAgentReview",
            CodexThreadSourceKind.SubAgentCompact => "subAgentCompact",
            CodexThreadSourceKind.SubAgentThreadSpawn => "subAgentThreadSpawn",
            CodexThreadSourceKind.SubAgentOther => "subAgentOther",
            _ => "unknown",
        };

    private static string MapThreadSortDirection(CodexThreadSortDirection sortDirection)
        => sortDirection == CodexThreadSortDirection.Asc ? "asc" : "desc";

    private static string MapThreadSource(CodexThreadSource threadSource)
        => threadSource switch
        {
            CodexThreadSource.User => "user",
            CodexThreadSource.Subagent => "subagent",
            CodexThreadSource.MemoryConsolidation => "memory_consolidation",
            _ => "user",
        };

    private static string MapThreadStartSource(CodexThreadStartSource startSource)
        => startSource == CodexThreadStartSource.Clear ? "clear" : "startup";

    private static string MapThreadGoalStatus(CodexThreadGoalStatus status)
        => status switch
        {
            CodexThreadGoalStatus.Blocked => "blocked",
            CodexThreadGoalStatus.UsageLimited => "usageLimited",
            CodexThreadGoalStatus.Paused => "paused",
            CodexThreadGoalStatus.BudgetLimited => "budgetLimited",
            CodexThreadGoalStatus.Complete => "complete",
            _ => "active",
        };

    private static CodexThreadGoalStatus ParseThreadGoalStatus(string? status)
        => status switch
        {
            "blocked" => CodexThreadGoalStatus.Blocked,
            "usageLimited" => CodexThreadGoalStatus.UsageLimited,
            "paused" => CodexThreadGoalStatus.Paused,
            "budgetLimited" or "budget_limited" => CodexThreadGoalStatus.BudgetLimited,
            "complete" => CodexThreadGoalStatus.Complete,
            _ => CodexThreadGoalStatus.Active,
        };

    private static CodexThreadSource? ParseThreadSource(string? value)
        => value switch
        {
            "user" => CodexThreadSource.User,
            "subagent" => CodexThreadSource.Subagent,
            "memory_consolidation" => CodexThreadSource.MemoryConsolidation,
            _ => null,
        };

    private static CodexThreadStartSource? ParseThreadStartSource(string? value)
        => value switch
        {
            "startup" => CodexThreadStartSource.Startup,
            "clear" => CodexThreadStartSource.Clear,
            _ => null,
        };

    private static CodexThreadSortDirection? ParseThreadSortDirection(string? value)
        => value switch
        {
            "asc" => CodexThreadSortDirection.Asc,
            "desc" => CodexThreadSortDirection.Desc,
            _ => null,
        };

    internal static CodexThreadUnsubscribeStatus ParseThreadUnsubscribeStatus(string? value)
        => value switch
        {
            "notSubscribed" => CodexThreadUnsubscribeStatus.NotSubscribed,
            "unsubscribed" => CodexThreadUnsubscribeStatus.Unsubscribed,
            _ => CodexThreadUnsubscribeStatus.NotLoaded,
        };

    private static DateTimeOffset ParseDateTimeOffset(JsonObject payload, string name)
    {
        JsonNode? node = GetNode(payload, name);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<long>(out long seconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }

            if (value.TryGetValue<string>(out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
            {
                return parsed;
            }
        }

        return DateTimeOffset.UnixEpoch;
    }

    private static (string? Name, string? Version) ParseUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return (null, null);
        }

        string trimmed = userAgent.Split(" (", 2, StringSplitOptions.None)[0].Trim();
        int slash = trimmed.IndexOf('/');
        if (slash > 0 && slash < trimmed.Length - 1)
        {
            return (trimmed[..slash], trimmed[(slash + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
        }

        string[] parts = trimmed.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2)
        {
            return (parts[0], parts[1]);
        }

        return (trimmed, null);
    }

    private static CodexGitInfo? ParseGitInfo(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexGitInfo
        {
            Branch = GetString(payload, "branch"),
            OriginUrl = GetString(payload, "originUrl"),
            Sha = GetString(payload, "sha"),
        };
    }

    private static JsonObject BuildThreadMetadataGitInfoUpdatePayload(CodexThreadMetadataGitInfoUpdate gitInfo)
    {
        JsonObject payload = new();

        if (gitInfo.BranchSpecified)
        {
            payload["branch"] = gitInfo.Branch;
        }

        if (gitInfo.OriginUrlSpecified)
        {
            payload["originUrl"] = gitInfo.OriginUrl;
        }

        if (gitInfo.ShaSpecified)
        {
            payload["sha"] = gitInfo.Sha;
        }

        return payload;
    }

    private static CodexPlanType ParsePlanType(string? value)
        => value switch
        {
            "free" => CodexPlanType.Free,
            "go" => CodexPlanType.Go,
            "plus" => CodexPlanType.Plus,
            "pro" => CodexPlanType.Pro,
            "prolite" => CodexPlanType.Prolite,
            "team" => CodexPlanType.Team,
            "self_serve_business_usage_based" => CodexPlanType.SelfServeBusinessUsageBased,
            "business" => CodexPlanType.Business,
            "enterprise_cbp_usage_based" => CodexPlanType.EnterpriseCbpUsageBased,
            "enterprise" => CodexPlanType.Enterprise,
            "edu" => CodexPlanType.Edu,
            "promax" => CodexPlanType.Promax,
            "self_serve_business_prolite" => CodexPlanType.SelfServeBusinessProlite,
            "ent26" => CodexPlanType.Ent26,
            "hc_consumption" => CodexPlanType.HcConsumption,
            "law" => CodexPlanType.Law,
            "finserv" => CodexPlanType.Finserv,
            "edu_plus" => CodexPlanType.EduPlus,
            "edu_pro" => CodexPlanType.EduPro,
            "sci" => CodexPlanType.Sci,
            "sci_plus" => CodexPlanType.SciPlus,
            _ => CodexPlanType.Unknown,
        };

    private static CodexAuthMode ParseAuthMode(string? value)
        => value switch
        {
            "apikey" => CodexAuthMode.ApiKey,
            "chatgpt" => CodexAuthMode.Chatgpt,
            "chatgptAuthTokens" => CodexAuthMode.ChatgptAuthTokens,
            "agentIdentity" => CodexAuthMode.AgentIdentity,
            "amazonBedrock" => CodexAuthMode.AmazonBedrock,
            "gcp" => CodexAuthMode.Gcp,
            "headers" => CodexAuthMode.Headers,
            "personalAccessToken" => CodexAuthMode.PersonalAccessToken,
            "bedrockApiKey" => CodexAuthMode.BedrockApiKey,
            "bedrockAccessKeys" => CodexAuthMode.BedrockAccessKeys,
            _ => CodexAuthMode.Unknown,
        };

    private static CodexAuthMode ParseAccountTypeAsAuthMode(string? value)
        => value switch
        {
            "apiKey" => CodexAuthMode.ApiKey,
            "chatgpt" => CodexAuthMode.Chatgpt,
            "chatgptAuthTokens" => CodexAuthMode.ChatgptAuthTokens,
            "amazonBedrock" => CodexAuthMode.AmazonBedrock,
            "gcp" => CodexAuthMode.Gcp,
            "headers" => CodexAuthMode.Headers,
            "personalAccessToken" => CodexAuthMode.PersonalAccessToken,
            "bedrockApiKey" => CodexAuthMode.BedrockApiKey,
            "bedrockAccessKeys" => CodexAuthMode.BedrockAccessKeys,
            _ => CodexAuthMode.Unknown,
        };

    private static CodexLoginCancelStatus ParseLoginCancelStatus(string? value)
        => value switch
        {
            "canceled" => CodexLoginCancelStatus.Canceled,
            "notFound" => CodexLoginCancelStatus.NotFound,
            _ => CodexLoginCancelStatus.Unknown,
        };

    private static CodexProcessOutputStream ParseProcessOutputStream(string? value)
        => value switch
        {
            "stdout" => CodexProcessOutputStream.Stdout,
            "stderr" => CodexProcessOutputStream.Stderr,
            _ => CodexProcessOutputStream.Unknown,
        };

    private static CodexHookEventName ParseHookEventName(string? value)
        => value switch
        {
            "preToolUse" => CodexHookEventName.PreToolUse,
            "permissionRequest" => CodexHookEventName.PermissionRequest,
            "postToolUse" => CodexHookEventName.PostToolUse,
            "preCompact" => CodexHookEventName.PreCompact,
            "postCompact" => CodexHookEventName.PostCompact,
            "sessionStart" => CodexHookEventName.SessionStart,
            "userPromptSubmit" => CodexHookEventName.UserPromptSubmit,
            "stop" => CodexHookEventName.Stop,
            _ => CodexHookEventName.Unknown,
        };

    private static CodexHookExecutionMode ParseHookExecutionMode(string? value)
        => value switch
        {
            "sync" => CodexHookExecutionMode.Sync,
            "async" => CodexHookExecutionMode.Async,
            _ => CodexHookExecutionMode.Unknown,
        };

    private static CodexHookHandlerType ParseHookHandlerType(string? value)
        => value switch
        {
            "command" => CodexHookHandlerType.Command,
            "prompt" => CodexHookHandlerType.Prompt,
            "agent" => CodexHookHandlerType.Agent,
            _ => CodexHookHandlerType.Unknown,
        };

    private static CodexHookOutputEntryKind ParseHookOutputEntryKind(string? value)
        => value switch
        {
            "warning" => CodexHookOutputEntryKind.Warning,
            "stop" => CodexHookOutputEntryKind.Stop,
            "feedback" => CodexHookOutputEntryKind.Feedback,
            "context" => CodexHookOutputEntryKind.Context,
            "error" => CodexHookOutputEntryKind.Error,
            _ => CodexHookOutputEntryKind.Unknown,
        };

    private static CodexHookRunStatus ParseHookRunStatus(string? value)
        => value switch
        {
            "running" => CodexHookRunStatus.Running,
            "completed" => CodexHookRunStatus.Completed,
            "failed" => CodexHookRunStatus.Failed,
            "blocked" => CodexHookRunStatus.Blocked,
            "stopped" => CodexHookRunStatus.Stopped,
            _ => CodexHookRunStatus.Unknown,
        };

    private static CodexHookScope ParseHookScope(string? value)
        => value switch
        {
            "thread" => CodexHookScope.Thread,
            "turn" => CodexHookScope.Turn,
            _ => CodexHookScope.Unknown,
        };

    private static CodexHookSourceKind ParseHookSourceKind(string? value)
        => value switch
        {
            "system" => CodexHookSourceKind.System,
            "user" => CodexHookSourceKind.User,
            "project" => CodexHookSourceKind.Project,
            "mdm" => CodexHookSourceKind.Mdm,
            "sessionFlags" => CodexHookSourceKind.SessionFlags,
            "plugin" => CodexHookSourceKind.Plugin,
            "cloudRequirements" => CodexHookSourceKind.CloudRequirements,
            "legacyManagedConfigFile" => CodexHookSourceKind.LegacyManagedConfigFile,
            "legacyManagedConfigMdm" => CodexHookSourceKind.LegacyManagedConfigMdm,
            _ => CodexHookSourceKind.Unknown,
        };

    private static CodexRealtimeConversationVersion ParseRealtimeConversationVersion(string? value)
        => value switch
        {
            "v1" => CodexRealtimeConversationVersion.V1,
            "v2" => CodexRealtimeConversationVersion.V2,
            _ => CodexRealtimeConversationVersion.Unknown,
        };

    private static CodexFuzzyFileSearchMatchType ParseFuzzyFileSearchMatchType(string? value)
        => value switch
        {
            "file" => CodexFuzzyFileSearchMatchType.File,
            "directory" => CodexFuzzyFileSearchMatchType.Directory,
            _ => CodexFuzzyFileSearchMatchType.Unknown,
        };

    private static CodexMcpServerStartupState ParseMcpServerStartupState(string? value)
        => value switch
        {
            "starting" => CodexMcpServerStartupState.Starting,
            "ready" => CodexMcpServerStartupState.Ready,
            "failed" => CodexMcpServerStartupState.Failed,
            "cancelled" => CodexMcpServerStartupState.Cancelled,
            _ => CodexMcpServerStartupState.Unknown,
        };

    private static CodexRemoteControlConnectionStatus ParseRemoteControlConnectionStatus(string? value)
        => value switch
        {
            "disabled" => CodexRemoteControlConnectionStatus.Disabled,
            "connecting" => CodexRemoteControlConnectionStatus.Connecting,
            "connected" => CodexRemoteControlConnectionStatus.Connected,
            "errored" => CodexRemoteControlConnectionStatus.Errored,
            _ => CodexRemoteControlConnectionStatus.Unknown,
        };

    private static CodexWindowsSandboxSetupMode ParseWindowsSandboxSetupMode(string? value)
        => value switch
        {
            "elevated" => CodexWindowsSandboxSetupMode.Elevated,
            "unelevated" => CodexWindowsSandboxSetupMode.Unelevated,
            _ => CodexWindowsSandboxSetupMode.Unknown,
        };

    private static CodexModelRerouteReason ParseModelRerouteReason(string? value)
        => value switch
        {
            "highRiskCyberActivity" => CodexModelRerouteReason.HighRiskCyberActivity,
            _ => CodexModelRerouteReason.Unknown,
        };

    private static CodexModelVerificationValue ParseModelVerificationValue(string? value)
        => value switch
        {
            "trustedAccessForCyber" => CodexModelVerificationValue.TrustedAccessForCyber,
            _ => CodexModelVerificationValue.Unknown,
        };

    private static CodexTextPosition ParseTextPosition(JsonObject? payload)
        => new()
        {
            Column = GetInt(payload, "column") ?? 0,
            Line = GetInt(payload, "line") ?? 0,
        };

    private static CodexTextRange? ParseTextRange(JsonObject? payload)
    {
        if (payload is null)
        {
            return null;
        }

        return new CodexTextRange
        {
            End = ParseTextPosition(GetObject(payload, "end")),
            Start = ParseTextPosition(GetObject(payload, "start")),
        };
    }

    private static CodexHookOutputEntry ParseHookOutputEntry(JsonObject payload)
        => new()
        {
            Kind = ParseHookOutputEntryKind(GetString(payload, "kind")),
            Text = GetString(payload, "text") ?? string.Empty,
        };

    private static CodexHookRunSummary ParseHookRunSummary(JsonObject payload)
        => new()
        {
            CompletedAt = GetLongAny(payload, "completedAt"),
            DisplayOrder = GetInt(payload, "displayOrder") ?? 0,
            DurationMs = GetLongAny(payload, "durationMs"),
            Entries = GetNode(payload, "entries") is JsonArray entriesArray
                ? entriesArray.OfType<JsonObject>().Select(ParseHookOutputEntry).ToArray()
                : [],
            EventName = ParseHookEventName(GetString(payload, "eventName")),
            ExecutionMode = ParseHookExecutionMode(GetString(payload, "executionMode")),
            HandlerType = ParseHookHandlerType(GetString(payload, "handlerType")),
            Id = GetString(payload, "id") ?? string.Empty,
            Scope = ParseHookScope(GetString(payload, "scope")),
            Source = ParseHookSourceKind(GetString(payload, "source")),
            SourcePath = GetString(payload, "sourcePath") ?? string.Empty,
            StartedAt = GetLongAny(payload, "startedAt") ?? 0,
            Status = ParseHookRunStatus(GetString(payload, "status")),
            StatusMessage = GetString(payload, "statusMessage"),
        };

    private static CodexThreadRealtimeAudioChunk ParseThreadRealtimeAudioChunk(JsonObject? payload)
        => payload is null
            ? new CodexThreadRealtimeAudioChunk()
            : new CodexThreadRealtimeAudioChunk
            {
                Data = GetString(payload, "data") ?? string.Empty,
                ItemId = GetString(payload, "itemId"),
                NumChannels = GetInt(payload, "numChannels") ?? 0,
                SampleRate = GetInt(payload, "sampleRate") ?? 0,
                SamplesPerChannel = GetInt(payload, "samplesPerChannel"),
            };

    private static IReadOnlyList<int> ParseIntList(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonValue>()
            .Select(value =>
            {
                if (value.TryGetValue<int>(out int intValue))
                {
                    return intValue;
                }

                if (value.TryGetValue<long>(out long longValue))
                {
                    return checked((int)longValue);
                }

                return 0;
            })
            .ToArray();
    }

    private static IReadOnlyList<CodexModelVerificationValue> ParseModelVerificationValues(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonValue>()
            .Select(value => ParseModelVerificationValue(value.TryGetValue<string>(out string? text) ? text : null))
            .ToArray();
    }

    private static IReadOnlyList<CodexFuzzyFileSearchResult> ParseFuzzyFileSearchResults(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array
            .OfType<JsonObject>()
            .Select(payload => new CodexFuzzyFileSearchResult
            {
                FileName = GetString(payload, "fileName") ?? string.Empty,
                Indices = ParseIntList(GetNode(payload, "indices")),
                MatchType = ParseFuzzyFileSearchMatchType(GetString(payload, "matchType")),
                Path = GetString(payload, "path") ?? string.Empty,
                Root = GetString(payload, "root") ?? string.Empty,
                Score = GetInt(payload, "score") ?? 0,
            })
            .ToArray();
    }

    private static CodexSessionSourceKind ParseSessionSourceKind(string? value)
        => value switch
        {
            "cli" => CodexSessionSourceKind.Cli,
            "vscode" => CodexSessionSourceKind.Vscode,
            "exec" => CodexSessionSourceKind.Exec,
            "appServer" => CodexSessionSourceKind.AppServer,
            _ => CodexSessionSourceKind.Unknown,
        };

    private static JsonObject BuildGitInfoPayload(CodexGitInfo gitInfo)
    {
        JsonObject payload = new();

        if (!string.IsNullOrWhiteSpace(gitInfo.Branch))
        {
            payload["branch"] = gitInfo.Branch;
        }

        if (!string.IsNullOrWhiteSpace(gitInfo.OriginUrl))
        {
            payload["originUrl"] = gitInfo.OriginUrl;
        }

        if (!string.IsNullOrWhiteSpace(gitInfo.Sha))
        {
            payload["sha"] = gitInfo.Sha;
        }

        return payload;
    }

    private static CodexSessionSource ParseSessionSource(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return new CodexSessionSourceValue(ParseSessionSourceKind(text));
        }

        if (node is JsonObject payload)
        {
            if (GetString(payload, "custom") is string custom)
            {
                return new CodexCustomSessionSource(custom);
            }

            JsonNode? subAgentNode = GetNode(payload, "subAgent");
            if (subAgentNode is not null)
            {
                return new CodexSubAgentSessionSource(ParseSubAgentSource(subAgentNode));
            }
        }

        return new CodexSessionSourceValue(CodexSessionSourceKind.Unknown);
    }

    private static CodexSubAgentSource ParseSubAgentSource(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return text switch
            {
                "review" => new CodexSubAgentSourceValue(CodexSubAgentSourceKind.Review),
                "compact" => new CodexSubAgentSourceValue(CodexSubAgentSourceKind.Compact),
                "memory_consolidation" => new CodexSubAgentSourceValue(CodexSubAgentSourceKind.MemoryConsolidation),
                _ => new CodexOtherSubAgentSource(text),
            };
        }

        if (node is JsonObject payload)
        {
            if (GetObject(payload, "threadSpawn") is JsonObject threadSpawn)
            {
                return new CodexThreadSpawnSubAgentSource(ParseThreadSpawn(threadSpawn));
            }

            if (GetString(payload, "other") is string other)
            {
                return new CodexOtherSubAgentSource(other);
            }
        }

        return new CodexOtherSubAgentSource(string.Empty);
    }

    private static CodexThreadSpawn ParseThreadSpawn(JsonObject payload)
        => new()
        {
            AgentNickname = GetString(payload, "agentNickname"),
            AgentRole = GetString(payload, "agentRole"),
            Depth = GetInt(payload, "depth") ?? 0,
            ParentThreadId = GetString(payload, "parentThreadId") ?? string.Empty,
        };

    private static string NormalizeEventType(string? value)
        => string.IsNullOrWhiteSpace(value) ? "unknown" : value.Replace('/', '.');

    private static JsonObject? GetObject(JsonObject? payload, string name)
        => GetNode(payload, name) as JsonObject;

    private static JsonObject? GetObjectAny(JsonObject? payload, params string[] names)
        => GetNodeAny(payload, names) as JsonObject;

    private static JsonNode? GetNode(JsonObject? payload, string name)
        => payload is not null && payload.TryGetPropertyValue(name, out JsonNode? node) ? node : null;

    private static JsonNode? GetNodeAny(JsonObject? payload, params string[] names)
    {
        if (payload is null)
        {
            return null;
        }

        foreach (string name in names)
        {
            if (payload.TryGetPropertyValue(name, out JsonNode? node))
            {
                return node;
            }
        }

        return null;
    }

    private static string? GetString(JsonObject? payload, string name)
        => GetNode(payload, name)?.GetValue<string>();

    private static string? GetStringOrScalar(JsonObject? payload, string name)
    {
        if (GetNode(payload, name) is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<string>(out string? text))
        {
            return text;
        }

        if (value.TryGetValue<long>(out long longValue))
        {
            return longValue.ToString(CultureInfo.InvariantCulture);
        }

        if (value.TryGetValue<int>(out int intValue))
        {
            return intValue.ToString(CultureInfo.InvariantCulture);
        }

        return value.ToJsonString();
    }

    private static string? GetStringAny(JsonObject? payload, params string[] names)
    {
        if (GetNodeAny(payload, names) is JsonValue value && value.TryGetValue<string>(out string? result))
        {
            return result;
        }

        return null;
    }

    private static bool? GetBool(JsonObject? payload, string name)
    {
        JsonNode? node = GetNode(payload, name);
        if (node is JsonValue value && value.TryGetValue<bool>(out bool result))
        {
            return result;
        }

        return null;
    }

    private static bool? GetBoolAny(JsonObject? payload, params string[] names)
    {
        JsonNode? node = GetNodeAny(payload, names);
        if (node is JsonValue value && value.TryGetValue<bool>(out bool result))
        {
            return result;
        }

        return null;
    }

    private static int? GetInt(JsonObject? payload, string name)
    {
        JsonNode? node = GetNode(payload, name);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out int result))
            {
                return result;
            }

            if (value.TryGetValue<long>(out long longResult))
            {
                return checked((int)longResult);
            }
        }

        return null;
    }

    private static int? GetIntAny(JsonObject? payload, params string[] names)
    {
        long? value = GetLongAny(payload, names);
        if (value.HasValue)
        {
            return checked((int)value.Value);
        }

        return null;
    }

    private static long? GetLongAny(JsonObject? payload, params string[] names)
    {
        JsonNode? node = GetNodeAny(payload, names);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<long>(out long result))
            {
                return result;
            }

            if (value.TryGetValue<int>(out int intResult))
            {
                return intResult;
            }

            if (value.TryGetValue<double>(out double doubleResult))
            {
                return checked((long)doubleResult);
            }

            if (value.TryGetValue<string>(out string? text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static double? GetDoubleAny(JsonObject? payload, params string[] names)
    {
        JsonNode? node = GetNodeAny(payload, names);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out double result))
            {
                return result;
            }

            if (value.TryGetValue<long>(out long longResult))
            {
                return longResult;
            }

            if (value.TryGetValue<int>(out int intResult))
            {
                return intResult;
            }

            if (value.TryGetValue<string>(out string? text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static DateTimeOffset? ParseNullableDateTimeOffset(JsonObject? payload, params string[] names)
    {
        JsonNode? node = GetNodeAny(payload, names);
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out long seconds))
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        if (value.TryGetValue<int>(out int intSeconds))
        {
            return DateTimeOffset.FromUnixTimeSeconds(intSeconds);
        }

        if (value.TryGetValue<double>(out double doubleSeconds))
        {
            return DateTimeOffset.FromUnixTimeSeconds(checked((long)doubleSeconds));
        }

        if (value.TryGetValue<string>(out string? text))
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedSeconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(parsedSeconds);
            }

            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
            {
                return parsed;
            }
        }

        return null;
    }
}
