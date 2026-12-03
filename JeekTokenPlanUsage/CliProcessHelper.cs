using System.Diagnostics;
using System.Text;

namespace JeekTokenPlanUsage;

/// Shared helpers for locating and launching provider CLI tools cleanly on Windows,
/// including proxy environment propagation and safe process-tree cleanup.
internal static class CliProcessHelper
{
    private const int WhereTimeoutMs = 5000;
    private const string EmptyMcpConfigJson = "{\"mcpServers\":{}}";

    /// Returns a clean, dedicated temporary directory with no repository or project config
    /// files so spawned provider CLIs do not scan git repos or load project MCP/hooks.
    public static string GetNeutralWorkingDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "JeekTokenPlanUsage", "cli-probe");
        try
        {
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            return Path.GetTempPath();
        }
    }

    /// Returns a path to an empty MCP config JSON file (`{"mcpServers":{}}`) inside the
    /// neutral working directory, used with `--strict-mcp-config` so usage probes never
    /// launch user or project MCP servers.
    public static string GetEmptyMcpConfigPath()
    {
        string path = Path.Combine(GetNeutralWorkingDirectory(), "empty-mcp.json");
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != EmptyMcpConfigJson)
                File.WriteAllText(path, EmptyMcpConfigJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch { }
        return path;
    }

    /// Resolves a CLI executable from explicit candidate paths first, then PATH via where.exe.
    public static string? ResolveExecutable(
        IEnumerable<string> candidatePaths,
        IEnumerable<string> pathNames)
    {
        foreach (string candidate in candidatePaths)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return candidate;
        }

        foreach (string name in pathNames)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            string? resolved = TryWhere(name);
            if (resolved is not null)
                return resolved;
        }

        return null;
    }

    /// Builds a hidden, redirected ProcessStartInfo for an executable, .cmd, or .ps1 launcher.
    public static ProcessStartInfo CreateStartInfo(
        string executablePath,
        IReadOnlyList<string> arguments,
        Uri? proxyProbeUri = null,
        bool removeClaudeEnv = false,
        bool removeAntigravityEnv = false)
    {
        string lower = executablePath.ToLowerInvariant();
        ProcessStartInfo psi;
        if (lower.EndsWith(".cmd", StringComparison.Ordinal) || lower.EndsWith(".bat", StringComparison.Ordinal))
        {
            psi = new ProcessStartInfo("cmd.exe");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(executablePath);
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);
        }
        else if (lower.EndsWith(".ps1", StringComparison.Ordinal))
        {
            psi = new ProcessStartInfo("powershell.exe");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(executablePath);
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);
        }
        else
        {
            psi = new ProcessStartInfo(executablePath);
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);
        }

        psi.WorkingDirectory = GetNeutralWorkingDirectory();
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;

        ApplyProxyEnvironment(psi, proxyProbeUri);
        if (removeClaudeEnv)
        {
            psi.Environment.Remove("CLAUDECODE");
            psi.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");
        }
        if (removeAntigravityEnv)
        {
            RemoveAntigravityHostEnvironment(psi.Environment);
            // Prevent background quota polls from spawning `agy --bg-updater` -> `agy --version`,
            // which opens a visible Windows Terminal window on Windows 11.
            psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        }

        return psi;
    }

    /// Builds a child process environment dictionary starting from the current process
    /// environment, with proxy propagation and optional host-environment sanitization.
    public static Dictionary<string, string> BuildChildEnvironment(
        Uri? proxyProbeUri = null,
        bool removeClaudeEnv = false,
        bool removeAntigravityEnv = false)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
                env[key] = value;
        }

        if (proxyProbeUri is not null)
        {
            Uri? proxy = AppProxy.ResolveProxy(proxyProbeUri);
            if (proxy is not null)
            {
                string uri = proxy.AbsoluteUri;
                env["HTTP_PROXY"] = uri;
                env["HTTPS_PROXY"] = uri;
                env["ALL_PROXY"] = uri;
                env["http_proxy"] = uri;
                env["https_proxy"] = uri;
                env["all_proxy"] = uri;
                env.Remove("NO_PROXY");
                env.Remove("no_proxy");
            }
            else
            {
                env.Remove("HTTP_PROXY");
                env.Remove("HTTPS_PROXY");
                env.Remove("ALL_PROXY");
                env.Remove("http_proxy");
                env.Remove("https_proxy");
                env.Remove("all_proxy");
            }
        }

        if (removeClaudeEnv)
        {
            env.Remove("CLAUDECODE");
            env.Remove("CLAUDE_CODE_ENTRYPOINT");
        }
        if (removeAntigravityEnv)
        {
            RemoveAntigravityHostEnvironment(env);
            env["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        }

        return env;
    }

    /// Strips Antigravity ACP/agent host overrides and synthetic SSH markers so `agy`
    /// reads the user's normal desktop credentials (Windows Credential Manager) instead
    /// of switching to isolated ACP data directories or SSH file-based token storage.
    private static void RemoveAntigravityHostEnvironment<TValue>(IDictionary<string, TValue> env)
    {
        var toRemove = new List<string>();
        foreach (string key in env.Keys)
        {
            if (key.StartsWith("ANTIGRAVITY_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("AGY_", StringComparison.OrdinalIgnoreCase)
                || key.Equals("GEMINI_HOME", StringComparison.OrdinalIgnoreCase)
                || key.Equals("GEMINI_DIR", StringComparison.OrdinalIgnoreCase)
                || key.Equals("SSH_CONNECTION", StringComparison.OrdinalIgnoreCase)
                || key.Equals("SSH_CLIENT", StringComparison.OrdinalIgnoreCase)
                || key.Equals("SSH_TTY", StringComparison.OrdinalIgnoreCase))
            {
                toRemove.Add(key);
            }
        }

        foreach (string key in toRemove)
            env.Remove(key);
    }

    /// Propagates the user's configured proxy mode into child CLI processes.
    public static void ApplyProxyEnvironment(ProcessStartInfo psi, Uri? probeUri)
    {
        if (probeUri is null)
            return;

        Uri? proxy = AppProxy.ResolveProxy(probeUri);
        if (proxy is not null)
        {
            string uri = proxy.AbsoluteUri;
            psi.Environment["HTTP_PROXY"] = uri;
            psi.Environment["HTTPS_PROXY"] = uri;
            psi.Environment["ALL_PROXY"] = uri;
            psi.Environment["http_proxy"] = uri;
            psi.Environment["https_proxy"] = uri;
            psi.Environment["all_proxy"] = uri;
            psi.Environment.Remove("NO_PROXY");
            psi.Environment.Remove("no_proxy");
        }
        else
        {
            // Direct mode or no system proxy: neutralize inherited proxy env vars when Direct is chosen.
            psi.Environment.Remove("HTTP_PROXY");
            psi.Environment.Remove("HTTPS_PROXY");
            psi.Environment.Remove("ALL_PROXY");
            psi.Environment.Remove("http_proxy");
            psi.Environment.Remove("https_proxy");
            psi.Environment.Remove("all_proxy");
        }
    }

    public static void TryKillProcessTree(Process? process)
    {
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    /// Runs a short one-shot command and captures stdout/stderr with timeout and cancellation support.
    public static async Task<CliCommandResult> RunAsync(
        ProcessStartInfo psi,
        TimeSpan timeout,
        CancellationToken ct,
        string? stdinText = null)
    {
        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new CliCommandResult(false, "", "", null, false, "Process.Start returned false");
        }
        catch (Exception ex)
        {
            return new CliCommandResult(false, "", "", null, false, ex.Message);
        }

        if (stdinText is not null)
            await process.StandardInput.WriteAsync(stdinText);
        process.StandardInput.Close();

        Task<string> outTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            return new CliCommandResult(false, "", "", null, true, "timeout");
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }

        string stdout = await outTask;
        string stderr = await errTask;
        return new CliCommandResult(process.ExitCode == 0, stdout, stderr, process.ExitCode, false, null);
    }

    public static string TrimSnippet(string text, int maxLen = 100)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        string singleLine = string.Join(" ", text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(static s => s.Trim()));
        return singleLine.Length <= maxLen ? singleLine : singleLine[..maxLen].TrimEnd() + "…";
    }

    private static string? TryWhere(string name)
    {
        try
        {
            var psi = new ProcessStartInfo("where.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(name);
            using Process? p = Process.Start(psi);
            if (p is null)
                return null;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(WhereTimeoutMs))
            {
                TryKillProcessTree(p);
                return null;
            }
            if (p.ExitCode != 0)
                return null;
            return output
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(static line => line.Trim())
                .FirstOrDefault(static line => line.Length > 0 && File.Exists(line));
        }
        catch
        {
            return null;
        }
    }

    public readonly record struct CliCommandResult(
        bool Succeeded,
        string Stdout,
        string Stderr,
        int? ExitCode,
        bool TimedOut,
        string? Error);
}
