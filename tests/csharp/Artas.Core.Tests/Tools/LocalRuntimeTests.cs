using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Artas.AI.Contracts;
using Artas.AI.Runtime;
using Artas.Core.Errors;
using Artas.Core.Models;
using Artas.Core.Privacy;
using Artas.Execution.Reasoning;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class LocalRuntimeTests
{
    [Fact]
    public void LocalServerReadyTimeoutScalesWithColdModelSizeWithinBounds()
    {
        Assert.Equal(TimeSpan.FromSeconds(180), LocalLlamaReasoningProvider.EstimateServerReadyTimeout(0));
        Assert.Equal(TimeSpan.FromSeconds(180), LocalLlamaReasoningProvider.EstimateServerReadyTimeout(532_517_120));

        var dense9B = LocalLlamaReasoningProvider.EstimateServerReadyTimeout(5_680_522_464);
        Assert.True(dense9B > TimeSpan.FromSeconds(270));
        Assert.True(dense9B < TimeSpan.FromSeconds(310));
        Assert.Equal(TimeSpan.FromSeconds(600), LocalLlamaReasoningProvider.EstimateServerReadyTimeout(32_897_838_496));
    }

    [Fact]
    public async Task RuntimeInstallerExtractsOnlyValidatedWindowsPayload()
    {
        var directory = CreateTempDirectory();
        try
        {
            var cache = Path.Combine(directory, "cache");
            var target = Path.Combine(directory, "runtime");
            Directory.CreateDirectory(cache);
            var serverBytes = Encoding.UTF8.GetBytes("server");
            var implBytes = Encoding.UTF8.GetBytes("implementation");
            var archive = CreateWindowsArchive(
                Path.Combine(cache, "runtime.zip"),
                serverBytes,
                implBytes,
                includeTraversalEntry: false,
                includeUtilityExecutable: true);
            var artifact = ArtifactFor(archive, serverBytes, implBytes);

            var result = await new LlamaRuntimeInstaller(new HttpClient()).InstallAsync(artifact, target, cache, CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.False(result.Skipped);
            Assert.True(File.Exists(Path.Combine(target, "llama-server.exe")));
            Assert.True(File.Exists(Path.Combine(target, "llama-server-impl.dll")));
            Assert.False(File.Exists(Path.Combine(target, "llama-cli.exe")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RuntimeInstallerRejectsTraversalAndNeverOverwritesManualRuntime()
    {
        var directory = CreateTempDirectory();
        try
        {
            var cache = Path.Combine(directory, "cache");
            var target = Path.Combine(directory, "runtime");
            Directory.CreateDirectory(cache);
            var serverBytes = Encoding.UTF8.GetBytes("server");
            var implBytes = Encoding.UTF8.GetBytes("implementation");
            var archive = CreateWindowsArchive(Path.Combine(cache, "runtime.zip"), serverBytes, implBytes, includeTraversalEntry: true, includeUtilityExecutable: false);
            var artifact = ArtifactFor(archive, serverBytes, implBytes);

            var traversalResult = await new LlamaRuntimeInstaller(new HttpClient()).InstallAsync(artifact, target, cache, CancellationToken.None);

            Assert.False(traversalResult.Success);
            Assert.DoesNotContain("pinned hashes verified", traversalResult.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(directory, "escape")));

            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "user-file.txt"), "keep");
            var validArchive = CreateWindowsArchive(Path.Combine(cache, "runtime.zip"), serverBytes, implBytes, includeTraversalEntry: false, includeUtilityExecutable: false);
            artifact = ArtifactFor(validArchive, serverBytes, implBytes);
            var manualResult = await new LlamaRuntimeInstaller(new HttpClient()).InstallAsync(artifact, target, cache, CancellationToken.None);

            Assert.False(manualResult.Success);
            Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "user-file.txt")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task HybridProviderUsesLocalFirstAndReportsActualMode()
    {
        var local = new FakeProvider(new ReasoningResponse("local answer", ReasoningMode.FastLocal, "local:test", false, TotalTokens: 3));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true, TotalTokens: 9));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

        Assert.Equal("local answer", response.Text);
        Assert.False(response.UsedExternalProvider);
        Assert.Equal(1, local.Calls);
        Assert.Equal(0, api.Calls);
    }

    [Fact]
    public async Task HybridProviderPreservesStrongLocalLane()
    {
        var local = new FakeProvider(new ReasoningResponse("strong local answer", ReasoningMode.StrongLocal, "local:test", false, TotalTokens: 3));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true, TotalTokens: 9));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None);

        Assert.Equal("strong local answer", response.Text);
        Assert.Equal(ReasoningMode.StrongLocal, local.LastRequestedMode);
        Assert.Equal(0, api.Calls);
    }

    [Fact]
    public async Task HybridProviderFallsBackTransparentlyWhenLocalUnavailable()
    {
        var local = new FakeProvider(null, new ArtasException(ArtasErrorCode.CapabilityUnavailable, "local missing"));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true, TotalTokens: 9));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

        Assert.Equal("api answer", response.Text);
        Assert.True(response.UsedExternalProvider);
        Assert.Equal(1, local.Calls);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task HybridProviderHonoursDisabledCloudFallbackForLocalFirstRequests()
    {
        var local = new FakeProvider(null, new ArtasException(ArtasErrorCode.CapabilityUnavailable, "local missing"));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true, TotalTokens: 9));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false, CloudFallbackAllowed: false), CancellationToken.None));

        Assert.Equal("local missing", error.UserMessage);
        Assert.Equal(1, local.Calls);
        Assert.Equal(0, api.Calls);
    }

    [Fact]
    public async Task HybridProviderDoesNotAttemptCloudInLocalOnlyMode()
    {
        var local = new FakeProvider(null, new ArtasException(ArtasErrorCode.CapabilityUnavailable, "local missing"));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("local_only", 12000, new PrivacyCustomRules(false, true, true, false, false)));

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

        Assert.Equal("local missing", error.UserMessage);
        Assert.Equal(1, local.Calls);
        Assert.Equal(0, api.Calls);
    }

    [Fact]
    public async Task HybridProviderHonoursDisabledLocalFallbackForExplicitApiOnlyRequests()
    {
        var local = new FakeProvider(new ReasoningResponse("local answer", ReasoningMode.StrongLocal, "local:test", false));
        var api = new FakeProvider(null, new ArtasException(ArtasErrorCode.CapabilityUnavailable, "api missing"));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.Api, false, false, LocalFallbackAllowed: false), CancellationToken.None));

        Assert.Equal("api missing", error.UserMessage);
        Assert.Equal(1, api.Calls);
        Assert.Equal(0, local.Calls);
    }

    [Fact]
    public async Task HybridProviderRuntimeApiOnlyForcesApiWithoutLocalFallback()
    {
        var local = new FakeProvider(new ReasoningResponse("local answer", ReasoningMode.FastLocal, "local:test", false));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var runtime = new RuntimeReasoningSettings(new JsonObject());
        runtime.SetApiOnly(true);
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)), runtime);

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

        Assert.Equal("api answer", response.Text);
        Assert.Equal(ReasoningMode.Api, api.LastRequestedMode);
        Assert.Equal(0, local.Calls);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task HybridProviderRecordsLocalSuccessRouteState()
    {
        var store = new OperatorRouteStateStore();
        var local = new FakeProvider(new ReasoningResponse("local answer", ReasoningMode.FastLocal, "local:test.gguf", false));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var provider = new HybridReasoningProvider(local, api, routeStateStore: store);

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, true, false), CancellationToken.None);

        Assert.Equal("local answer", response.Text);
        var snapshot = store.Snapshot;
        Assert.Equal(OperatorEffectiveRouteKind.Local, snapshot.Route);
        Assert.Equal(OperatorReasoningProviderClass.LocalModel, snapshot.EffectiveProviderClass);
        Assert.Equal(OperatorThinkingState.Enabled, snapshot.ThinkingState);
        Assert.Equal("local:test.gguf", snapshot.EffectiveModelId);
        Assert.NotNull(snapshot.RouteEvaluatedAt);
    }

    [Fact]
    public async Task HybridProviderRecordsFallbackRouteState()
    {
        var store = new OperatorRouteStateStore();
        var local = new FakeProvider(null, new ArtasException(ArtasErrorCode.CapabilityUnavailable, "local missing"));
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var provider = new HybridReasoningProvider(local, api, new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)), routeStateStore: store);

        var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

        Assert.True(response.UsedExternalProvider);
        var snapshot = store.Snapshot;
        Assert.Equal(OperatorEffectiveRouteKind.Fallback, snapshot.Route);
        Assert.Equal(OperatorReasoningProviderClass.DeepSeekApi, snapshot.EffectiveProviderClass);
        Assert.Equal(OperatorThinkingState.NotApplicable, snapshot.ThinkingState);
        Assert.Equal("deepseek-chat", snapshot.EffectiveModelId);
    }

    [Fact]
    public async Task HybridProviderExposesEvaluatingStateBeforeRouteCompletion()
    {
        var store = new OperatorRouteStateStore();
        OperatorRouteRuntimeSnapshot? observed = null;
        var local = new FakeProvider(
            new ReasoningResponse("local answer", ReasoningMode.FastLocal, "local:test.gguf", false),
            beforeReturn: () => observed = store.Snapshot);
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var provider = new HybridReasoningProvider(local, api, routeStateStore: store);

        await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

        Assert.NotNull(observed);
        Assert.Equal(OperatorEffectiveRouteKind.Evaluating, observed.Route);
        Assert.Null(observed.RouteEvaluatedAt);
        Assert.NotNull(observed.RouteEvaluationStartedAt);
        Assert.Equal(OperatorEffectiveRouteKind.Local, store.Snapshot.Route);
        Assert.Null(store.Snapshot.RouteEvaluationStartedAt);
    }

    [Fact]
    public async Task HybridProviderDoesNotLeaveEvaluatingStateAfterCancellation()
    {
        var store = new OperatorRouteStateStore();
        var local = new FakeProvider(null, new OperationCanceledException());
        var api = new FakeProvider(new ReasoningResponse("api answer", ReasoningMode.Api, "deepseek-chat", true));
        var provider = new HybridReasoningProvider(local, api, routeStateStore: store);

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

        var snapshot = store.Snapshot;
        Assert.Equal(OperatorEffectiveRouteKind.Unknown, snapshot.Route);
        Assert.Null(snapshot.RouteEvaluationStartedAt);
        Assert.NotNull(snapshot.RouteEvaluatedAt);
        Assert.Contains("отмен", snapshot.RouteErrorSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HybridProviderRecordsPrivacyBlockedRouteState()
    {
        var store = new OperatorRouteStateStore();
        var local = new FakeProvider(new ReasoningResponse("local answer", ReasoningMode.StrongLocal, "local:test.gguf", false));
        var api = new FakeProvider(null, new ArtasException(ArtasErrorCode.PrivacyBlocked, "privacy blocked"));
        var provider = new HybridReasoningProvider(local, api, routeStateStore: store);

        await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.Api, false, false, LocalFallbackAllowed: false), CancellationToken.None));

        var snapshot = store.Snapshot;
        Assert.Equal(OperatorEffectiveRouteKind.Blocked, snapshot.Route);
        Assert.Equal(OperatorReasoningProviderClass.Unknown, snapshot.EffectiveProviderClass);
        Assert.Equal("privacy blocked", snapshot.RouteErrorSummary);
    }

    [Fact]
    public void RouteStateStoreRecordsPrivacyDecisionWithoutPayload()
    {
        var store = new OperatorRouteStateStore();
        var gateway = new PrivacyGateway("hybrid", 100, new PrivacyCustomRules(true, true, true, true, true));
        store.Attach(gateway);
        var secret = "sk-1111111111aaaaaaaaaaaaaaaa";
        var prompt = secret + "\n" + new string('x', 180);

        var prepared = gateway.InspectOutbound(prompt, "deepseek", "chat", containsFileContext: true, containsMemoryContext: false);

        Assert.NotNull(prepared.Text);
        var snapshot = store.Snapshot;
        Assert.Equal(OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization, snapshot.OutboundState);
        Assert.True(snapshot.OutboundRedactionCount > 0);
        Assert.True(snapshot.OutboundSecretFindingCount > 0);
        Assert.True(snapshot.OutboundMinimized);
        Assert.True(snapshot.OutboundContainsFileContext);
        Assert.False(snapshot.OutboundContainsMemoryContext);
        Assert.Equal("deepseek", snapshot.OutboundProvider);
        Assert.Equal("chat", snapshot.OutboundPurpose);
        Assert.DoesNotContain(secret, snapshot.OutboundProvider ?? string.Empty);
        Assert.DoesNotContain(secret, snapshot.OutboundPurpose ?? string.Empty);
    }

    [Fact]
    public void RouteStateStoreRecordsBlockedPrivacyDecision()
    {
        var store = new OperatorRouteStateStore();
        var gateway = new PrivacyGateway("local_only", 12000, new PrivacyCustomRules(false, true, true, false, false));
        store.Attach(gateway);

        var prepared = gateway.InspectOutbound("prompt", "deepseek", "chat");

        Assert.Null(prepared.Text);
        Assert.Equal(OperatorOutboundPrivacyStateKind.Blocked, store.Snapshot.OutboundState);
        Assert.Equal("deepseek", store.Snapshot.OutboundProvider);
        Assert.NotNull(store.Snapshot.OutboundEvaluatedAt);
    }

    [Fact]
    public async Task LocalProviderFailsClosedWhenModelIsMissing()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new JsonObject
            {
                ["model_path"] = Path.Combine(directory, "missing.gguf"),
                ["llama_bin_dir"] = Path.Combine(directory, "runtime"),
                ["server_port"] = 18491,
                ["runtime_auto_download"] = false,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "cache"));

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

            Assert.Contains("GGUF", error.UserMessage, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(directory, "runtime")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static RuntimeArtifact ArtifactFor(string archivePath, byte[] serverBytes, byte[] implBytes)
    {
        var info = new FileInfo(archivePath);
        return new RuntimeArtifact(
            "cpu",
            "test runtime",
            Path.GetFileName(archivePath),
            "https://example.invalid/runtime.zip",
            info.Length,
            HashBytes(File.ReadAllBytes(archivePath)),
            HashBytes(serverBytes),
            HashBytes(implBytes));
    }

    private static string CreateWindowsArchive(string path, byte[] serverBytes, byte[] implBytes, bool includeTraversalEntry, bool includeUtilityExecutable)
    {
        using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
        {
            WriteZipFile(archive, "llama-b9999/llama-server.exe", serverBytes);
            WriteZipFile(archive, "llama-b9999/llama-server-impl.dll", implBytes);
            WriteZipFile(archive, "llama-b9999/support.dll", Encoding.UTF8.GetBytes("library"));
            if (includeUtilityExecutable)
            {
                WriteZipFile(archive, "llama-b9999/llama-cli.exe", Encoding.UTF8.GetBytes("utility"));
            }

            if (includeTraversalEntry)
            {
                WriteZipFile(archive, "../escape", Encoding.UTF8.GetBytes("bad"));
            }
        }

        return path;
    }

    private static void WriteZipFile(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-runtime-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeProvider(ReasoningResponse? response, Exception? error = null, Action? beforeReturn = null) : IReasoningProvider
    {
        public int Calls { get; private set; }

        public ReasoningMode LastRequestedMode { get; private set; }

        public ReasoningMode Mode => ReasoningMode.FastLocal;

        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequestedMode = request.PreferredMode;
            if (error is not null)
            {
                throw error;
            }

            beforeReturn?.Invoke();
            return Task.FromResult(response!);
        }
    }
}
