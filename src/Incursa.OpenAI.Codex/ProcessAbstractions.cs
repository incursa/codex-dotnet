using System.Diagnostics;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;

namespace Incursa.OpenAI.Codex;

// Traceability: REQ-CODEX-SDK-TRANSPORT-0233, REQ-CODEX-SDK-TRANSPORT-0236, REQ-CODEX-SDK-HELPERS-0314.

/// <summary>Effective local launch settings. The environment may contain credentials.</summary>
public sealed record CodexProcessStartInfo(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>Starts a dedicated local process with redirected UTF-8 streams.</summary>
public interface ICodexProcessLauncher
{
    /// <summary>Starts an owned process.</summary>
    Task<ICodexProcess> StartAsync(CodexProcessStartInfo startInfo, CancellationToken cancellationToken);
}

/// <summary>One owned runtime process. Disposal must release all pipes and stop the process.</summary>
public interface ICodexProcess : IAsyncDisposable
{
    /// <summary>Runtime output.</summary>
    TextReader StandardOutput { get; }

    /// <summary>Runtime diagnostics.</summary>
    TextReader StandardError { get; }

    /// <summary>Runtime input.</summary>
    TextWriter StandardInput { get; }

    /// <summary>Local process identifier.</summary>
    int? ProcessId { get; }

    /// <summary>Whether the process has exited.</summary>
    bool HasExited { get; }

    /// <summary>Exit code after termination.</summary>
    int ExitCode { get; }

    /// <summary>Waits for process termination.</summary>
    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>Terminates the process.</summary>
    void Kill();
}

internal sealed class ProcessCodexProcessLauncher : ICodexProcessLauncher
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<ICodexProcess> StartAsync(CodexProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        ProcessStartInfo processStartInfo = new()
        {
            FileName = startInfo.FileName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };

        foreach (string argument in startInfo.Arguments)
        {
            processStartInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(startInfo.WorkingDirectory))
        {
            processStartInfo.WorkingDirectory = startInfo.WorkingDirectory;
        }

        processStartInfo.Environment.Clear();
        foreach (KeyValuePair<string, string> pair in startInfo.Environment)
        {
            processStartInfo.Environment[pair.Key] = pair.Value;
        }

        Process process = new()
        {
            StartInfo = processStartInfo,
            EnableRaisingEvents = true,
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start Codex process '{startInfo.FileName}'.");
        }

        await Task.Yield();
        return new ProcessCodexProcess(process);
    }
}

internal sealed class ProcessCodexProcess : ICodexProcess
{
    private readonly Process _process;

    public ProcessCodexProcess(Process process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        StandardOutput = process.StandardOutput;
        StandardError = process.StandardError;
        StandardInput = process.StandardInput;
    }

    public TextReader StandardOutput { get; }

    public TextReader StandardError { get; }

    public TextWriter StandardInput { get; }

    public int? ProcessId => _process.HasExited ? null : _process.Id;

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    public async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        if (_process.HasExited)
        {
            return;
        }

        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Kill()
    {
        if (_process.HasExited)
        {
            return;
        }

        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore best-effort shutdown failures.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(1));
                try
                {
                    await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Kill();
                }
            }
        }
        catch
        {
            // Ignore best-effort shutdown failures.
        }
        finally
        {
            _process.Dispose();
        }
    }
}

internal static class CodexExecutableResolver
{
    private const string OriginatorMarker = "codex_sdk_dotnet";

    public static bool IsAvailable(CodexClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.CodexPathOverride))
        {
            return TryResolveExecutable(options.CodexPathOverride!, out _);
        }

        return FindOnPath() is not null;
    }

    public static string Resolve(CodexClientOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.CodexPathOverride))
        {
            string path = options.CodexPathOverride!;
            return !Path.IsPathRooted(path) && path.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
                ? Path.GetFullPath(path)
                : path;
        }

        string? fromPath = FindOnPath();
        if (fromPath is not null)
        {
            return fromPath;
        }

        throw new FileNotFoundException("Unable to locate the Codex executable. Set CodexClientOptions.CodexPathOverride or ensure `codex` is on PATH.");
    }

    public static IReadOnlyDictionary<string, string> BuildEnvironment(CodexClientOptions options)
    {
        Dictionary<string, string> env = options.Environment is null
            ? Environment.GetEnvironmentVariables()
                .Cast<DictionaryEntry>()
                .Where(entry => entry.Key is string key && entry.Value is string)
                .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.Ordinal)
            : new Dictionary<string, string>(options.Environment, StringComparer.Ordinal);

        env[EnvironmentVariables.OriginatorMarker] = OriginatorMarker;
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            env[EnvironmentVariables.ApiKey] = options.ApiKey!;
        }

        return env;
    }

    private static string? FindOnPath()
        => FindOnPath("codex");

    private static bool TryResolveExecutable(string executableNameOrPath, out string resolvedPath)
    {
        if (LooksLikePath(executableNameOrPath))
        {
            if (File.Exists(executableNameOrPath))
            {
                resolvedPath = executableNameOrPath;
                return true;
            }

            resolvedPath = string.Empty;
            return false;
        }

        string? fromPath = FindOnPath(executableNameOrPath);
        if (fromPath is not null)
        {
            resolvedPath = fromPath;
            return true;
        }

        resolvedPath = string.Empty;
        return false;
    }

    private static bool LooksLikePath(string value)
        => Path.IsPathRooted(value)
            || value.Contains(Path.DirectorySeparatorChar)
            || value.Contains(Path.AltDirectorySeparatorChar);

    private static string? FindOnPath(string executableName)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string[] candidates = OperatingSystem.IsWindows()
            ? Path.HasExtension(executableName)
                ? [executableName]
                : [$"{executableName}.exe", $"{executableName}.cmd", $"{executableName}.bat", executableName]
            : [executableName];

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (string candidate in candidates)
            {
                string fullPath = Path.Combine(directory, candidate);
                if (File.Exists(fullPath))
                {
                    return fullPath;
                }
            }
        }

        return null;
    }

    private static class EnvironmentVariables
    {
        public const string ApiKey = "CODEX_API_KEY";

        public const string OriginatorMarker = "CODEX_INTERNAL_ORIGINATOR_OVERRIDE";
    }
}
