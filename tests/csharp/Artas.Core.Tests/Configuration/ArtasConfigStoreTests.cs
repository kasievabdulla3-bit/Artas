using System.Text.Json.Nodes;
using Artas.Core.Configuration;
using Artas.Core.Errors;
using Artas.Infrastructure.Configuration;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class ArtasConfigStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "artas-config-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _filePath;

    public ArtasConfigStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "artas_config.json");
    }

    [Fact]
    public async Task SavePatch_RejectsSecretKeysAndDoesNotWrite()
    {
        var store = new ArtasConfigStore(_filePath);
        var patch = new Dictionary<string, JsonNode?> { ["deepseek_api_key"] = "secret" };

        await Assert.ThrowsAsync<ArtasException>(() => store.SavePatchAsync(patch, CancellationToken.None));

        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public async Task SavePatch_PreservesUnknownKeys()
    {
        var store = new ArtasConfigStore(_filePath);
        await store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["future_key"] = 42, ["palette_width"] = 700 }, CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(42, loaded.Settings["future_key"]!.GetValue<int>());
        Assert.Equal(700, loaded.Settings["palette_width"]!.GetValue<long>());
    }

    [Fact]
    public async Task Load_CorruptConfigPreservesFileAndFailsClosed()
    {
        await File.WriteAllTextAsync(_filePath, "{ not json");
        var store = new ArtasConfigStore(_filePath);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(ArtasConfigLoadStatus.CorruptUsingFailClosedDefaults, loaded.Status);
        Assert.Equal("local_only", loaded.Settings["privacy_mode"]!.GetValue<string>());
        Assert.False(loaded.Settings["deepseek_enabled"]!.GetValue<bool>());
        Assert.Equal("{ not json", await File.ReadAllTextAsync(_filePath));
    }

    [Fact]
    public async Task SavePatch_CorruptExistingConfigIsNotOverwritten()
    {
        await File.WriteAllTextAsync(_filePath, "{ not json");
        var store = new ArtasConfigStore(_filePath);

        await Assert.ThrowsAsync<ArtasException>(() => store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["palette_width"] = 700 }, CancellationToken.None));

        Assert.Equal("{ not json", await File.ReadAllTextAsync(_filePath));
    }

    [Fact]
    public async Task Load_V1ConfigMigratesWithoutLegacyOverlayKeys()
    {
        await File.WriteAllTextAsync(_filePath, """{"overlay_enabled":true,"palette_width":720}""");
        var store = new ArtasConfigStore(_filePath);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(ArtasConfigLoadStatus.Migrated, loaded.Status);
        Assert.False(loaded.Settings.ContainsKey("overlay_enabled"));
        Assert.True(File.Exists(_filePath + ".pre-v2-migration-backup"));
        var rewritten = JsonNode.Parse(await File.ReadAllTextAsync(_filePath))!.AsObject();
        Assert.False(rewritten.ContainsKey("overlay_enabled"));
    }

    [Fact]
    public async Task SavePatch_ExistingSecretKeyIsRemovedOnNextLegitimateSave()
    {
        await File.WriteAllTextAsync(_filePath, """{"config_schema_version":2,"deepseek_api_key":"secret","palette_width":680}""");
        var store = new ArtasConfigStore(_filePath);

        await store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["palette_height"] = 500 }, CancellationToken.None);

        var rewritten = JsonNode.Parse(await File.ReadAllTextAsync(_filePath))!.AsObject();
        Assert.False(rewritten.ContainsKey("deepseek_api_key"));
        Assert.Equal(500, rewritten["palette_height"]!.GetValue<int>());
    }


    [Fact]
    public async Task Load_V1MigrationRemovesPlaintextSecretKeysFromRewrittenConfig()
    {
        await File.WriteAllTextAsync(_filePath, """{"overlay_enabled":true,"deepseek_api_key":"abc123","palette_width":720}""");
        var store = new ArtasConfigStore(_filePath);

        await store.LoadAsync(CancellationToken.None);

        var rewritten = JsonNode.Parse(await File.ReadAllTextAsync(_filePath))!.AsObject();
        Assert.False(rewritten.ContainsKey("deepseek_api_key"));
        Assert.DoesNotContain("abc123", await File.ReadAllTextAsync(_filePath));
    }


    [Fact]
    public async Task SavePatch_PreservesNewerSchemaVersion()
    {
        await File.WriteAllTextAsync(_filePath, """{"config_schema_version":3,"future_setting":true}""");
        var store = new ArtasConfigStore(_filePath);

        await store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["palette_width"] = 700 }, CancellationToken.None);

        var rewritten = JsonNode.Parse(await File.ReadAllTextAsync(_filePath))!.AsObject();
        Assert.Equal(3, rewritten["config_schema_version"]!.GetValue<int>());
    }


    [Fact]
    public async Task Load_DuplicateTopLevelSettingIsTreatedAsCorruptAndDoesNotThrow()
    {
        await File.WriteAllTextAsync(_filePath, """{"palette_width":680,"palette_width":720}""");
        var store = new ArtasConfigStore(_filePath);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(ArtasConfigLoadStatus.CorruptUsingFailClosedDefaults, loaded.Status);
        Assert.Equal("""{"palette_width":680,"palette_width":720}""", await File.ReadAllTextAsync(_filePath));
    }


    [Fact]
    public async Task SavePatch_DuplicateTopLevelSettingIsNotOverwritten()
    {
        await File.WriteAllTextAsync(_filePath, """{"palette_width":680,"palette_width":720}""");
        var store = new ArtasConfigStore(_filePath);

        await Assert.ThrowsAsync<ArtasException>(() => store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["palette_height"] = 500 }, CancellationToken.None));

        Assert.Equal("""{"palette_width":680,"palette_width":720}""", await File.ReadAllTextAsync(_filePath));
    }


    [Fact]
    public async Task SavePatch_AllowsPrivacySecretToggles()
    {
        var store = new ArtasConfigStore(_filePath);

        await store.SavePatchAsync(new Dictionary<string, JsonNode?> { ["privacy_custom_block_on_secrets"] = false }, CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.False(loaded.Settings["privacy_custom_block_on_secrets"]!.GetValue<bool>());
    }

    [Fact]
    public async Task SavePatch_ConcurrentPatchesDoNotLoseKeys()
    {
        var store = new ArtasConfigStore(_filePath);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(index => store.SavePatchAsync(
            new Dictionary<string, JsonNode?> { ["concurrent_key_" + index] = index },
            CancellationToken.None)));

        var loaded = await store.LoadAsync(CancellationToken.None);
        for (var index = 0; index < 12; index++)
        {
            Assert.Equal(index, loaded.Settings["concurrent_key_" + index]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task SavePatch_PersistsAppearanceChoices()
    {
        var store = new ArtasConfigStore(_filePath);

        await store.SavePatchAsync(new Dictionary<string, JsonNode?>
        {
            ["ui_accent"] = JsonValue.Create("iris"),
            ["ui_gray"] = JsonValue.Create("warm"),
            ["ui_corner"] = JsonValue.Create("large"),
            ["ui_density"] = JsonValue.Create("compact"),
        }, CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal("iris", loaded.Settings["ui_accent"]!.GetValue<string>());
        Assert.Equal("warm", loaded.Settings["ui_gray"]!.GetValue<string>());
        Assert.Equal("large", loaded.Settings["ui_corner"]!.GetValue<string>());
        Assert.Equal("compact", loaded.Settings["ui_density"]!.GetValue<string>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
