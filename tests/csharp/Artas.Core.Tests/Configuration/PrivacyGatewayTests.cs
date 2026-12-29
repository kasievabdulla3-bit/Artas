using Artas.Core.Configuration;
using Artas.Core.Privacy;
using Artas.Infrastructure.Privacy;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class PrivacyGatewayTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "artas-privacy-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LocalOnlyBlocksBeforeAnyExternalProviderCall()
    {
        var gateway = Gateway("local_only");

        var result = gateway.InspectOutbound("hello", "deepseek", "chat");

        Assert.Null(result.Text);
        Assert.False(result.Decision.Allowed);
        Assert.Contains("local_only", result.Decision.Reason);
    }

    [Fact]
    public void HybridRedactsSecretsAndMinimizesContext()
    {
        var gateway = Gateway("hybrid", maxChars: 120);
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        var result = gateway.InspectOutbound("prefix " + secret + " " + new string('x', 500), "deepseek", "chat");

        Assert.NotNull(result.Text);
        Assert.DoesNotContain(secret, result.Text);
        Assert.Contains(PrivacyGateway.Redaction, result.Text);
        Assert.True(result.Decision.Redactions > 0);
        Assert.True(result.Decision.TransmittedChars <= 140);
    }

    [Fact]
    public void PrivacyFirstBlocksWhenSecretsAreDetected()
    {
        var gateway = Gateway("privacy_first");

        var result = gateway.InspectOutbound("password=supersecretvalue", "deepseek", "chat");

        Assert.Null(result.Text);
        Assert.False(result.Decision.Allowed);
        Assert.Contains("privacy_first", result.Decision.Reason);
    }

    [Fact]
    public void PrivacyFirstBlocksFileAndMemoryContext()
    {
        var gateway = Gateway("privacy_first");

        Assert.Null(gateway.InspectOutbound("ordinary", "deepseek", "chat", containsFileContext: true).Text);
        Assert.Null(gateway.InspectOutbound("ordinary", "deepseek", "chat", containsMemoryContext: true).Text);
    }

    [Fact]
    public void CustomRulesCanFailClosedOrHonorExplicitUserChoice()
    {
        var restrictive = new PrivacyCustomRules(false, true, true, false, false);
        Assert.Null(new PrivacyGateway("custom", 12000, restrictive).InspectOutbound("ordinary", "deepseek", "chat").Text);

        var permissive = new PrivacyCustomRules(true, false, false, true, true);
        var secret = "password=supersecretvalue";
        var result = new PrivacyGateway("custom", 12000, permissive).InspectOutbound(secret, "deepseek", "chat");
        Assert.Equal(secret, result.Text);
    }

    [Fact]
    public void RuntimeModeUpdateChangesFutureOutboundDecisions()
    {
        var gateway = Gateway("hybrid");
        Assert.NotNull(gateway.InspectOutbound("ordinary", "deepseek", "chat").Text);

        Assert.True(gateway.TryUpdateMode("local_only"));
        var blocked = gateway.InspectOutbound("ordinary", "deepseek", "chat");

        Assert.Null(blocked.Text);
        Assert.Equal("local_only", blocked.Decision.Mode);
        Assert.False(gateway.TryUpdateMode("unexpected"));
        Assert.Equal("local_only", gateway.Mode);
    }

    [Fact]
    public void AuditSinkWritesOnlyMetadataAndStaysBounded()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        var sink = new JsonLinesPrivacyAuditSink(path);
        var gateway = Gateway("hybrid", sink: sink);
        var text = "sk-2222222222bbbbbbbbbbbbbbbb private user content";

        gateway.InspectOutbound(text, "deepseek", "chat", containsFileContext: true);

        var audit = File.ReadAllText(path);
        Assert.DoesNotContain(text, audit);
        Assert.DoesNotContain("private user content", audit);
        Assert.Contains("payload_hash", audit);
        Assert.Contains("openai_key", audit);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path) & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
        }

        var snapshot = sink.ReadRecent(10);
        var auditEvent = Assert.Single(snapshot.Events);
        Assert.True(auditEvent.Allowed);
        Assert.Equal("deepseek", auditEvent.Provider);
        Assert.Equal("chat", auditEvent.Purpose);
        Assert.True(auditEvent.OriginalChars > 0);
        Assert.Contains(auditEvent.Findings, finding => finding.Kind == "openai_key");
        Assert.True(auditEvent.ContainsFileContext);
        Assert.False(auditEvent.ContainsMemoryContext);
        Assert.False(auditEvent.Minimized);
        Assert.Null(auditEvent.CorrelationId);
        Assert.False(snapshot.ReadError);
        Assert.Equal(0, snapshot.InvalidLines);
    }

    [Fact]
    public void ThrowingDecisionObserverDoesNotSuppressAuditOrDecision()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        var sink = new JsonLinesPrivacyAuditSink(path);
        var gateway = Gateway("hybrid", sink: sink);
        gateway.DecisionRecorded += (_, _) => throw new InvalidOperationException("observer failure");

        var result = gateway.InspectOutbound("ordinary", "deepseek", "chat");

        Assert.NotNull(result.Text);
        Assert.True(result.Decision.Allowed);
        Assert.Single(sink.ReadRecent(10).Events);
    }

    [Fact]
    public void PrivacyAuditReaderSupportsLegacySchemaAndReportsMalformedLines()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        File.WriteAllText(path, "{\"ts\":1700000000.999,\"Allowed\":false,\"Provider\":\"deepseek\",\"Purpose\":\"chat\",\"Mode\":\"privacy_first\",\"OriginalChars\":20,\"TransmittedChars\":0,\"Findings\":[{\"Kind\":\"openai_key\",\"Count\":1}],\"Redactions\":0,\"Reason\":\"blocked\",\"PayloadFingerprint\":\"abc\"}\nnot-json\n");
        var sink = new JsonLinesPrivacyAuditSink(path);

        var snapshot = sink.ReadRecent(10);

        var auditEvent = Assert.Single(snapshot.Events);
        Assert.Equal(1700000000999, auditEvent.Timestamp.ToUnixTimeMilliseconds());
        Assert.False(auditEvent.Allowed);
        Assert.Equal("blocked", auditEvent.Reason);
        Assert.Null(auditEvent.ContainsFileContext);
        Assert.Null(auditEvent.ContainsMemoryContext);
        Assert.Null(auditEvent.Minimized);
        Assert.Null(auditEvent.CorrelationId);
        Assert.Equal(1, snapshot.InvalidLines);
    }

    [Fact]
    public void PrivacyAuditMetadataPersistsContextMinimizationAndCorrelationWithoutPayload()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        var sink = new JsonLinesPrivacyAuditSink(path);
        var gateway = Gateway("hybrid", maxChars: 120, sink: sink);

        var result = gateway.InspectOutbound("ordinary " + new string('x', 500), "deepseek", "chat", containsMemoryContext: true, correlationId: "run-123");

        Assert.NotNull(result.Text);
        var auditEvent = Assert.Single(sink.ReadRecent(10).Events);
        Assert.False(auditEvent.ContainsFileContext);
        Assert.True(auditEvent.ContainsMemoryContext);
        Assert.True(auditEvent.Minimized);
        Assert.Equal("run-123", auditEvent.CorrelationId);
        Assert.DoesNotContain(new string('x', 200), File.ReadAllText(path));
    }

    [Fact]
    public void BlockedPrivacyAuditMarksMinimizationNotApplicableInsteadOfSuccess()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        var sink = new JsonLinesPrivacyAuditSink(path);
        var gateway = Gateway("local_only", sink: sink);

        Assert.Null(gateway.InspectOutbound("ordinary " + new string('x', 500), "deepseek", "chat").Text);

        var auditEvent = Assert.Single(sink.ReadRecent(10).Events);
        Assert.False(auditEvent.Allowed);
        Assert.Null(auditEvent.Minimized);
        Assert.Equal(0, auditEvent.TransmittedChars);
    }

    [Fact]
    public void PrivacyAuditRetentionPruningLeavesExplicitBoundedMarker()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "privacy.jsonl");
        var sink = new JsonLinesPrivacyAuditSink(path);
        var gateway = Gateway("hybrid", sink: sink);
        gateway.InspectOutbound("ordinary", "deepseek", "chat");
        var template = File.ReadLines(path).Single();
        File.WriteAllLines(path, Enumerable.Repeat(template, 1400));

        gateway.InspectOutbound("ordinary", "deepseek", "chat");

        Assert.Contains(@"""type"":""retention_marker""", File.ReadLines(path).First());
        Assert.True(new FileInfo(path).Length <= 256 * 1024);
        var snapshot = sink.ReadRecent(100);
        Assert.True(snapshot.RetentionTruncated);
        Assert.Equal(1, snapshot.RetentionMarkerCount);
        Assert.Equal(0, snapshot.InvalidLines);
        Assert.NotEmpty(snapshot.Events);
    }

    [Fact]
    public void PrivacyAuditReaderRedactsSecretShapedPersistedMetadata()
    {
        Directory.CreateDirectory(_directory);
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        var path = Path.Combine(_directory, "privacy.jsonl");
        File.WriteAllText(path, @"{""ts"":1700000000,""allowed"":true,""provider"":""deepseek"",""purpose"":""chat"",""mode"":""hybrid"",""original_chars"":10,""transmitted_chars"":10,""findings"":[],""redactions"":0,""reason"":""prefix " + secret + @""",""payload_hash"":""abc"",""contains_file_context"":false,""contains_memory_context"":false,""minimized"":false}" + '\n');
        var sink = new JsonLinesPrivacyAuditSink(path);

        var auditEvent = Assert.Single(sink.ReadRecent(10).Events);

        Assert.DoesNotContain(secret, auditEvent.Reason);
        Assert.Contains(PrivacyGateway.Redaction, auditEvent.Reason);
    }

    [Fact]
    public void FromConfigUsesFailClosedCustomValuesWhenMalformed()
    {
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["privacy_mode"] = System.Text.Json.Nodes.JsonValue.Create("custom");
        settings["privacy_custom_allow_cloud"] = System.Text.Json.Nodes.JsonValue.Create("yes");

        var gateway = PrivacyGateway.FromConfig(settings);

        Assert.Null(gateway.InspectOutbound("ordinary", "deepseek", "chat").Text);
    }

    private static PrivacyGateway Gateway(string mode, int maxChars = 12000, IPrivacyAuditSink? sink = null) =>
        new(mode, maxChars, new PrivacyCustomRules(true, true, true, true, true), sink);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
