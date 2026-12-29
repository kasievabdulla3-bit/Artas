using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

internal sealed class McpStdioSession : IMcpClientSession
{
    private readonly Process _process;
    private readonly Task _stderrDrain;
    private int _nextId = 2;
    private bool _disposed;

    private McpStdioSession(Process process)
    {
        _process = process;
        _stderrDrain = DrainStandardErrorAsync(process.StandardError);
    }

    public bool IsAlive
    {
        get
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public static async Task<McpStdioSession> ConnectAsync(McpServerDefinition server, CancellationToken cancellationToken)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = server.Command,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        foreach (var argument in server.Arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (server.WorkingDirectory is not null)
        {
            process.StartInfo.WorkingDirectory = server.WorkingDirectory;
        }

        try
        {
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            process.Dispose();
            throw new InvalidOperationException("MCP server executable could not be started: " + error.Message, error);
        }

        var session = new McpStdioSession(process);
        try
        {
            var initialize = await session.RequestAsync("initialize", new JsonObject(), cancellationToken, id: 1).ConfigureAwait(false);
            if (initialize["result"] is null)
            {
                throw new InvalidOperationException("MCP server rejected or did not answer initialize.");
            }

            await session.NotifyAsync("notifications/initialized", cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<McpToolDefinition>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var response = await RequestAsync("tools/list", new JsonObject(), cancellationToken).ConfigureAwait(false);
        return McpToolListParser.Parse(response);
    }

    public Task<JsonObject> ReadCatalogAsync(string method, JsonObject parameters, CancellationToken token) =>
        method is "prompts/list" or "resources/list" or "prompts/get" or "resources/read"
            ? RequestAsync(method, parameters, token)
            : throw new InvalidOperationException("Unsupported MCP operation.");

    public Task<JsonObject> CallToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken) =>
        RequestAsync("tools/call", new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = arguments,
        }, cancellationToken);

    private async Task NotifyAsync(string method, CancellationToken cancellationToken)
    {
        var notification = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        await WriteLineAsync(notification, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonObject> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken, int? id = null)
    {
        ThrowIfDisposed();
        var requestId = id ?? _nextId++;
        var request = method == "initialize"
            ? McpJsonRpc.InitializeRequest(requestId)
            : McpJsonRpc.Request(requestId, method, parameters);
        await WriteLineAsync(request, cancellationToken).ConfigureAwait(false);
        var response = await ReadResponseAsync(requestId, cancellationToken).ConfigureAwait(false);
        return response ?? throw new InvalidOperationException("MCP server did not return a response to " + method + ".");
    }

    private async Task WriteLineAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await _process.StandardInput.WriteLineAsync(message.ToJsonString()).WaitAsync(cancellationToken).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonObject?> ReadResponseAsync(int id, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var line = await ReadLineBoundedAsync(_process.StandardOutput, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (line.Length > 1024 * 1024)
            {
                throw new InvalidOperationException("MCP server returned an oversized JSON-RPC line.");
            }

            if (line.Trim().Length == 0)
            {
                continue;
            }

            JsonObject message;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject parsed)
                {
                    continue;
                }

                message = parsed;
            }
            catch (JsonException)
            {
                continue;
            }

            if (McpJsonRpc.HasResponseId(message, id))
            {
                return message;
            }
        }

        return null;
    }

    private static async Task<string?> ReadLineBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        const int maxLineCharacters = 1024 * 1024;
        var builder = new System.Text.StringBuilder();
        var buffer = new char[1];
        while (true)
        {
            var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.Length == 0 ? null : builder.ToString();
            }

            if (buffer[0] == (char)10)
            {
                if (builder.Length != 0 && builder[^1] == (char)13)
                {
                    builder.Length--;
                }

                return builder.ToString();
            }

            builder.Append(buffer[0]);
            if (builder.Length > maxLineCharacters)
            {
                throw new InvalidOperationException("MCP server returned an oversized JSON-RPC line.");
            }
        }
    }

    private static async Task DrainStandardErrorAsync(StreamReader reader)
    {
        var buffer = new char[1024];
        try
        {
            while (await reader.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false) != 0)
            {
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        _process.Dispose();
    }
}
