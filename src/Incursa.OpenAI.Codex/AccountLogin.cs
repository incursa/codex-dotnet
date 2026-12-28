using System.Text.Json.Nodes;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-0020, REQ-CODEX-SDK-TRANSPORT-0240.

public sealed partial class CodexClient
{
    /// <summary>Signs in to Amazon Bedrock with an API key and region.</summary>
    public Task<CodexBedrockLoginResult> LoginWithBedrockApiKeyAsync(
        string apiKey, string region, string? providerId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        return LoginWithBedrockAsync(new JsonObject { ["type"] = "amazonBedrock", ["apiKey"] = apiKey },
            region, providerId, cancellationToken);
    }

    /// <summary>Signs in to Amazon Bedrock with AWS access keys and an optional session token.</summary>
    public Task<CodexBedrockLoginResult> LoginWithBedrockAccessKeysAsync(
        string accessKeyId, string secretAccessKey, string region, string? sessionToken = null,
        string? providerId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessKeyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretAccessKey);
        JsonObject credentials = new()
        {
            ["type"] = "amazonBedrockAccessKeys",
            ["accessKeyId"] = accessKeyId,
            ["secretAccessKey"] = secretAccessKey,
        };
        if (sessionToken is not null)
        {
            credentials["sessionToken"] = sessionToken;
        }

        return LoginWithBedrockAsync(credentials, region, providerId, cancellationToken);
    }

    private async Task<CodexBedrockLoginResult> LoginWithBedrockAsync(
        JsonObject credentials, string region, string? providerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        credentials["region"] = region;
        if (providerId is not null)
        {
            credentials["providerId"] = providerId;
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await AppServer(nameof(LoginWithBedrockAsync)).LoginWithBedrockAsync(credentials, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed partial class CodexAppServerTransport
{
    internal async Task<CodexBedrockLoginResult> LoginWithBedrockAsync(JsonObject credentials, CancellationToken cancellationToken)
    {
        JsonObject response = await RequestObjectAsync("account/login/start", credentials, cancellationToken).ConfigureAwait(false);
        return CodexProtocol.ParseLoginResult(response) as CodexBedrockLoginResult
            ?? throw new CodexInvalidRequestException("Expected a Bedrock login result.");
    }
}
