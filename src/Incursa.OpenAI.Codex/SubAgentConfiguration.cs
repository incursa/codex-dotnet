using System.Text;
using System.Text.Json;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-0013, REQ-CODEX-SDK-API-0205, REQ-CODEX-SDK-TRANSPORT-0238.

/// <summary>Client-scoped role selectable by the parent thread.</summary>
public sealed record CodexSubAgentDefinition(string Description)
{
    /// <summary>Developer guidance for this role.</summary>
    public string? Instructions { get; init; }

    /// <summary>Optional model override.</summary>
    public string? Model { get; init; }

    /// <summary>Optional reasoning effort override.</summary>
    public CodexReasoningEffort? ReasoningEffort { get; init; }

    /// <inheritdoc/>
    public override string ToString() => nameof(CodexSubAgentDefinition);
}

internal sealed partial class CodexAppServerTransport
{
    private string? _roleDirectory;

    private async Task AddRoleOverridesAsync(List<string> arguments, CancellationToken cancellationToken)
    {
        if (_options.SubAgents is not { Count: > 0 } roles)
        {
            return;
        }

        string cache = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(cache) || IsUnder(cache, Environment.CurrentDirectory) || IsUnder(cache, Path.GetTempPath()))
        {
            throw new InvalidOperationException("Role files require a private user directory outside the project and temporary directory.");
        }

        string directory = Path.Combine(cache, $"codex-roles-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _roleDirectory = directory;
        int index = 0;
        foreach ((string name, CodexSubAgentDefinition role) in roles)
        {
            if (string.IsNullOrEmpty(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                || name is "default_subagent_model" or "default_subagent_reasoning_effort" or "enabled" or "interrupt_message"
                    or "job_max_runtime_seconds" or "max_concurrent_threads_per_session" or "max_depth" or "max_threads")
            {
                throw new ArgumentException("Invalid or reserved role name.", nameof(roles));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(role.Description);
            string file = Path.Combine(directory, $"{index++}.toml");
            StringBuilder config = new();
            void Add(string key, string? value)
            {
                if (value is null)
                {
                    return;
                }

                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                config.Append(key).Append(" = ").AppendLine(JsonSerializer.Serialize(value));
            }

            Add("description", role.Description);
            Add("developer_instructions", role.Instructions);
            Add("model", role.Model);
            if (role.ReasoningEffort is { } effort)
            {
                Add("model_reasoning_effort", CodexProtocol.MapReasoningEffort(effort));
            }

            await File.WriteAllTextAsync(file, config.ToString(), cancellationToken).ConfigureAwait(false);
            arguments.Add("--config");
            arguments.Add($"agents.{name}.config_file={JsonSerializer.Serialize(file)}");
        }
    }

    private static bool IsUnder(string path, string root)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private void RemoveRoleFiles()
    {
        if (_roleDirectory is not { } directory)
        {
            return;
        }

        _roleDirectory = null;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
