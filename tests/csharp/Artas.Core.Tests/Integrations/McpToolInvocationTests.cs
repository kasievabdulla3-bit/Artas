using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Artas.Integrations;
using Artas.Integrations.Contracts;
using Xunit;

namespace Artas.Core.Tests.Integrations;

public sealed class McpToolInvocationTests
{
    [Fact]
    public async Task HttpInvocationExecutesToolsCallAndRedactsSecretLookingOutput()
    {
        using var server = new FakeMcpHttpServer();
        server.ToolText = "normal result sk-live-abcdefghijklmnopqrstuvwxyz";
        var definition = HttpDefinition(server.Url);
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(definition, CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>
            {
                ["query"] = "artas",
                ["limit"] = 3,
                ["nested"] = new Dictionary<string, object?> { ["enabled"] = true },
            }, CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.Contains("normal result", result.Text, StringComparison.Ordinal);
            Assert.Contains("[REDACTED_SECRET]", result.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-live-", result.Text, StringComparison.Ordinal);
            Assert.Equal("echo", server.LastToolName);
            Assert.Equal("artas", server.LastArguments?["query"]?.GetValue<string>());
            Assert.Equal(3, server.LastArguments?["limit"]?.GetValue<int>());
            Assert.True(server.LastArguments?["nested"]?["enabled"]?.GetValue<bool>());

            var connection = await manager.TestConnectionAsync("test", CancellationToken.None);
            Assert.True(connection.Success, connection.Message);
            Assert.Equal(1, connection.ToolCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InvocationRejectsDisabledServerWithoutConnecting()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url) with { Enabled = false }, CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("disabled", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, server.RequestCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InvocationRejectsOversizedArgumentPayloadBeforeConnecting()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>
            {
                ["tooLarge"] = new string('x', 70 * 1024),
            }, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("64 KiB", result.Message, StringComparison.Ordinal);
            Assert.Equal(0, server.RequestCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InvocationTimesOutAndReportsSafeFailure()
    {
        using var server = new FakeMcpHttpServer { ToolDelayMilliseconds = 3500 };
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url) with { TimeoutSeconds = 3 }, CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("timeout", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task ToolReportedErrorIsFailureAndDoesNotThrow()
    {
        using var server = new FakeMcpHttpServer { ReportToolError = true, ToolText = "tool specific failure" };
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.IsError);
            Assert.Contains("tool specific failure", result.Text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task ManagerPersistsAndReloadsServerCatalogForInvocation()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            var store = Path.Combine(directory, "mcp.json");
            using (var writer = new JsonMcpServerManager(store))
            {
                await writer.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);
            }

            using var reader = new JsonMcpServerManager(store);
            var result = await reader.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);

            Assert.True(result.Success, result.Message);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task DiscoveryCachePersistsAcrossManagerInstancesAndAvoidsRediscovery()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            var store = Path.Combine(directory, "mcp.json");
            using (var writer = new JsonMcpServerManager(store))
            {
                await writer.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);
                var tools = await writer.ListEnabledToolsAsync(CancellationToken.None);
                var echo = Assert.Single(tools);
                Assert.Equal("test", echo.ServerId);
                Assert.Equal("echo", echo.Name);
                Assert.Equal("test tool", echo.Description);
                Assert.Contains("query", echo.InputSchemaJson, StringComparison.Ordinal);
            }

            Assert.Equal(1, server.InitializeCount);
            using var reader = new JsonMcpServerManager(store);
            var cached = await reader.ListEnabledToolsAsync(CancellationToken.None);

            Assert.Single(cached);
            Assert.Equal(1, server.InitializeCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task PersistentHttpConnectionIsReusedAcrossInvocations()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);

            var first = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);
            var second = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None);

            Assert.True(first.Success, first.Message);
            Assert.True(second.Success, second.Message);
            Assert.Equal(1, server.InitializeCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task SavingServerDefinitionInvalidatesPersistentConnection()
    {
        using var server = new FakeMcpHttpServer();
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(HttpDefinition(server.Url), CancellationToken.None);
            Assert.True((await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None)).Success);

            await manager.SaveAsync(HttpDefinition(server.Url) with { DisplayName = "Updated MCP" }, CancellationToken.None);
            Assert.True((await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?>(), CancellationToken.None)).Success);

            Assert.Equal(2, server.InitializeCount);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task StdioInvocationExecutesRealPowerShellMcpServer()
    {
        const string script = "while(($l=[Console]::In.ReadLine()) -ne $null){$m=$l|ConvertFrom-Json;$r=@{};if($m.method -eq 'initialize'){$r=@{protocolVersion='2025-03-26';capabilities=@{}}};if($m.method -eq 'tools/list'){$r=@{tools=@(@{name='echo'})}};if($m.method -eq 'tools/call'){$r=@{content=@(@{type='text';text=('stdio:'+$m.params.arguments.text)});isError=$false}};if($m.method -ne 'notifications/initialized'){[Console]::Out.WriteLine((@{jsonrpc='2.0';id=$m.id;result=$r}|ConvertTo-Json -Compress -Depth 6))}}";
        var definition = new McpServerDefinition(
            "test",
            "Test MCP",
            "powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", script],
            Enabled: true,
            TrustLevel: McpTrustLevel.ProjectScoped,
            WorkingDirectory: null,
            TimeoutSeconds: 10);
        var directory = NewDirectory();
        try
        {
            using var manager = new JsonMcpServerManager(Path.Combine(directory, "mcp.json"));
            await manager.SaveAsync(definition, CancellationToken.None);

            var result = await manager.InvokeToolAsync("test", "echo", new Dictionary<string, object?> { ["text"] = "hello" }, CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.Contains("stdio:hello", result.Text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static McpServerDefinition HttpDefinition(string url) => new(
        "test",
        "Test MCP",
        string.Empty,
        [],
        Enabled: true,
        TrustLevel: McpTrustLevel.ProjectScoped,
        WorkingDirectory: null,
        TimeoutSeconds: 10,
        Transport: McpTransportKind.StreamableHttp,
        Url: url);

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-mcp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class FakeMcpHttpServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _acceptLoop;
        private readonly object _sync = new();

        public FakeMcpHttpServer()
        {
            var port = FreePort();
            Url = "http://127.0.0.1:" + port + "/mcp/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public string Url { get; }
        public string? ToolText { get; set; } = "mcp result";
        public int ToolDelayMilliseconds { get; set; }
        public bool ReportToolError { get; set; }
        public string? LastToolName { get; private set; }
        public JsonObject? LastArguments { get; private set; }
        public int RequestCount { get; private set; }
        public int InitializeCount { get; private set; }

        private static int FreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private async Task AcceptLoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(context));
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var message = JsonNode.Parse(body) as JsonObject;
                if (message is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                lock (_sync)
                {
                    RequestCount++;
                }

                var method = message["method"]?.GetValue<string>() ?? string.Empty;
                if (method == "notifications/initialized")
                {
                    context.Response.StatusCode = 202;
                    context.Response.Close();
                    return;
                }

                var id = message["id"]?.GetValue<int>() ?? 0;
                JsonObject response;
                switch (method)
                {
                    case "initialize":
                        lock (_sync)
                        {
                            InitializeCount++;
                        }

                        context.Response.Headers["mcp-session-id"] = "test-session";
                        response = Response(id, new JsonObject
                        {
                            ["protocolVersion"] = "2025-03-26",
                            ["capabilities"] = new JsonObject(),
                            ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1" },
                        });
                        break;
                    case "tools/list":
                        response = Response(id, new JsonObject
                        {
                            ["tools"] = new JsonArray(new JsonObject
                            {
                                ["name"] = "echo",
                                ["description"] = "test tool",
                                ["inputSchema"] = new JsonObject
                                {
                                    ["type"] = "object",
                                    ["properties"] = new JsonObject
                                    {
                                        ["query"] = new JsonObject { ["type"] = "string" },
                                        ["limit"] = new JsonObject { ["type"] = "integer" },
                                    },
                                },
                            }),
                        });
                        break;
                    case "tools/call":
                        LastToolName = message["params"]?["name"]?.GetValue<string>();
                        if (message["params"]?["arguments"] is JsonObject arguments)
                        {
                            LastArguments = (JsonObject)JsonNode.Parse(arguments.ToJsonString())!;
                        }

                        if (ToolDelayMilliseconds != 0)
                        {
                            await Task.Delay(ToolDelayMilliseconds).ConfigureAwait(false);
                        }

                        response = Response(id, new JsonObject
                        {
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = ToolText }),
                            ["isError"] = ReportToolError,
                        });
                        break;
                    default:
                        response = new JsonObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = id,
                            ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "method not found" },
                        };
                        break;
                }

                var bytes = Encoding.UTF8.GetBytes(response.ToJsonString());
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException)
            {
            }
        }

        private static JsonObject Response(int id, JsonObject result) => new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        };

        public void Dispose()
        {
            try
            {
                _listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
