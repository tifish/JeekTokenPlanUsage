using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using JeekTokenPlanUsage;

// JeekTokenPlanUsage unified MCP stdio adapter.
//
// Agents launch JeekTokenPlanUsageMcp.exe (or the fixed per-user copy).
// Debug launchers may pass --app to target a specific worktree instance.

var options = AdapterOptions.Parse(args);

using var stdin = new StreamReader(Console.OpenStandardInput(), AdapterText.Utf8);
await using var stdout = new StreamWriter(Console.OpenStandardOutput(), AdapterText.Utf8) { AutoFlush = true };

using var connection = new PipeConnection(options);

while (await stdin.ReadLineAsync().ConfigureAwait(false) is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
        continue;

    JsonNode? message;
    try
    {
        message = JsonNode.Parse(line);
    }
    catch (Exception ex)
    {
        await stdout.WriteLineAsync(
            AdapterText.RpcError(null, -32700, $"Parse error: {ex.Message}").ToJsonString()).ConfigureAwait(false);
        continue;
    }

    if (message is not null)
        await HandleAsync(message).ConfigureAwait(false);
}

async Task HandleAsync(JsonNode message)
{
    var envelope = message as JsonObject;
    var method = envelope?["method"]?.GetValue<string>();
    var id = envelope?["id"]?.DeepClone();

    var mayLaunch = options.AutoLaunch && method == "tools/call";

    string? response;
    try
    {
        response = await connection
            .SendAsync(message, AdapterText.ExpectsResponse(message), mayLaunch)
            .ConfigureAwait(false);
    }
    catch (Exception ex)
    {
        await stdout.WriteLineAsync(OfflineResponse(method, id, ex.Message).ToJsonString()).ConfigureAwait(false);
        return;
    }

    if (response is not null)
        await stdout.WriteLineAsync(response).ConfigureAwait(false);
}

JsonNode OfflineResponse(string? method, JsonNode? id, string reason) => method switch
{
    "initialize" => AdapterText.RpcResult(id, new JsonObject
    {
        ["protocolVersion"] = "2025-06-18",
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = options.ServerName,
            ["title"] = "JeekTokenPlanUsage",
            ["version"] = "1",
        },
    }),
    "ping" => AdapterText.RpcResult(id, new JsonObject()),
    "tools/list" => AdapterText.RpcResult(id, new JsonObject { ["tools"] = AppMcpContract.BuildToolList() }),
    "tools/call" => AdapterText.RpcResult(id, new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = $"JeekTokenPlanUsage is not reachable on {options.DescribePipes()}. "
                       + $"Start the app and retry. Details: {reason}",
        }),
        ["isError"] = true,
    }),
    _ => AdapterText.RpcError(id, -32601, $"Method not available while JeekTokenPlanUsage is closed: {method}"),
};

internal static class AdapterText
{
    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal static bool ExpectsResponse(JsonNode message) => message switch
    {
        JsonObject single => single["id"] is not null,
        JsonArray batch => batch.Any(item => item is JsonObject entry && entry["id"] is not null),
        _ => true,
    };

    internal static JsonObject RpcResult(JsonNode? id, JsonNode result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    internal static JsonObject RpcError(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

internal sealed record AdapterOptions(
    IReadOnlyList<string> PipeNames,
    bool AutoLaunch,
    string AppPath)
{
    public string ServerName => "jeek-token-plan-usage";

    public string DescribePipes() =>
        string.Join(" or ", PipeNames.Select(name => $@"\\.\pipe\{name}"));

    public static AdapterOptions Parse(string[] args)
    {
        string? pipe = null;
        string? instance = null;
        string? appPath = null;
        bool? launch = null;
        bool explicitDebugHint = false;

        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--surface" when value is not null:
                    // Accepted for backwards compatibility; there is a single unified surface.
                    if (value.Equals("debug", StringComparison.OrdinalIgnoreCase))
                        explicitDebugHint = true;
                    i++;
                    break;
                case "--pipe" when value is not null:
                    pipe = value;
                    i++;
                    break;
                case "--instance" when value is not null:
                    instance = value;
                    i++;
                    break;
                case "--app" when value is not null:
                    appPath = value;
                    i++;
                    break;
                case "--launch":
                    launch = true;
                    break;
                case "--no-launch":
                    launch = false;
                    break;
            }
        }

        var baseDirectory = AppContext.BaseDirectory;
        appPath ??= File.Exists(Path.Combine(baseDirectory, "JeekTokenPlanUsage.exe"))
            ? Path.Combine(baseDirectory, "JeekTokenPlanUsage.exe")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "JeekTokenPlanUsage", "JeekTokenPlanUsage.exe");
        appPath = Path.GetFullPath(appPath);
        baseDirectory = Path.GetDirectoryName(appPath)!;

        List<string> pipes;
        if (pipe is { Length: > 0 })
        {
            pipes = [pipe];
        }
        else
        {
            var derived = McpPipeNames.Resolve(instance ?? McpPipeNames.InstanceId(baseDirectory));
            var bare = McpPipeNames.PipeBase;
            pipes = explicitDebugHint || derived == bare
                ? [derived]
                : [derived, bare];
        }

        launch ??= !explicitDebugHint;
        return new AdapterOptions(pipes, launch.Value, appPath);
    }
}

internal sealed class PipeConnection(AdapterOptions options) : IDisposable
{
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public async Task<string?> SendAsync(JsonNode message, bool expectsResponse, bool mayLaunch)
    {
        var payload = message.ToJsonString();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var (reader, writer) = await ConnectAsync(mayLaunch).ConfigureAwait(false);
                await writer.WriteLineAsync(payload).ConfigureAwait(false);
                if (!expectsResponse)
                    return null;

                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (line.Length == 0)
                        continue;
                    if (JsonNode.Parse(line) is JsonObject reply && reply["id"] is null)
                        continue;
                    return line;
                }

                throw new IOException("The app closed the pipe before replying.");
            }
            catch (Exception) when (attempt == 0)
            {
                Reset();
            }
        }
    }

    private async Task<(StreamReader Reader, StreamWriter Writer)> ConnectAsync(bool mayLaunch)
    {
        if (_reader is { } reader && _writer is { } writer && _pipe?.IsConnected == true)
            return (reader, writer);

        Reset();

        try
        {
            await OpenAsync(500).ConfigureAwait(false);
        }
        catch (Exception) when (mayLaunch)
        {
            LaunchApp();
            await OpenAsync(30000).ConfigureAwait(false);
        }

        return (_reader!, _writer!);
    }

    private async Task OpenAsync(int timeoutMilliseconds)
    {
        Exception? lastError = null;
        foreach (var name in options.PipeNames)
        {
            var pipe = new NamedPipeClientStream(
                ".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(timeoutMilliseconds / options.PipeNames.Count + 1).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lastError = ex;
                await pipe.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            _pipe = pipe;
            _reader = new StreamReader(pipe, AdapterText.Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            _writer = new StreamWriter(pipe, AdapterText.Utf8, leaveOpen: true) { AutoFlush = true };
            return;
        }

        throw lastError ?? new IOException($"Could not connect to {options.DescribePipes()}.");
    }

    private void LaunchApp()
    {
        if (!File.Exists(options.AppPath))
            throw new FileNotFoundException("JeekTokenPlanUsage executable not found.", options.AppPath);

        Process.Start(new ProcessStartInfo
        {
            FileName = options.AppPath,
            WorkingDirectory = Path.GetDirectoryName(options.AppPath) ?? Environment.CurrentDirectory,
            UseShellExecute = true,
        });
    }

    private void Reset()
    {
        try { _reader?.Dispose(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _reader = null;
        _writer = null;
        _pipe = null;
    }

    public void Dispose() => Reset();
}
