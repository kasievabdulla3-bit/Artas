using Artas.Core.Errors;
using Artas.Infrastructure.Audio;
using Xunit;

namespace Artas.Core.Tests.Audio;

public sealed class PiperVoiceLibraryTests
{
    [Fact]
    public async Task ImportPersistsOwnerOnlyVoiceAndDoesNotDuplicateSameModel()
    {
        var root = CreateTempDirectory();
        try
        {
            var model = CreateVoiceModel(root);
            var storePath = Path.Combine(root, "voices.json");
            using var library = new JsonPiperVoiceLibrary(storePath);

            var imported = await library.ImportAsync("Голос А", model, CancellationToken.None);
            Assert.True(imported.Success);
            Assert.NotNull(imported.Profile);
            Assert.Equal("Голос А", imported.Profile!.DisplayName);
            Assert.True(imported.Profile.Id.StartsWith("voice-", StringComparison.Ordinal));
            Assert.True(File.Exists(storePath));
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(storePath) & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
            }

            var duplicate = await library.ImportAsync("Другое имя", model, CancellationToken.None);
            Assert.True(duplicate.Success);
            Assert.Contains("already", duplicate.Message, StringComparison.Ordinal);

            using var reloaded = new JsonPiperVoiceLibrary(storePath);
            var voices = await reloaded.ListAsync(CancellationToken.None);
            var voice = Assert.Single(voices);
            Assert.Equal(model, voice.ModelPath);
            Assert.Equal(new FileInfo(model).Length, voice.SizeBytes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportPersistsGgufVoiceWithoutRequiringOnnxSidecar()
    {
        var root = CreateTempDirectory();
        try
        {
            var model = Path.Combine(root, "voice.gguf");
            File.WriteAllBytes(model, [(byte)'G', (byte)'G', (byte)'U', (byte)'F', 1, 2, 3]);
            using var library = new JsonPiperVoiceLibrary(Path.Combine(root, "voices.json"));

            var imported = await library.ImportAsync("GGUF voice", model, CancellationToken.None);

            Assert.True(imported.Success, imported.Message);
            Assert.Equal(model, imported.Profile!.ModelPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportRejectsInvalidModelWithoutWritingLibrary()
    {
        var root = CreateTempDirectory();
        try
        {
            var missing = Path.Combine(root, "missing.onnx");
            var storePath = Path.Combine(root, "voices.json");
            using var library = new JsonPiperVoiceLibrary(storePath);

            var result = await library.ImportAsync("voice", missing, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("missing", result.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(storePath));
            Assert.Empty(await library.ListAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveOnlyRemovesCatalogEntryAndNeverDeletesUserModelFiles()
    {
        var root = CreateTempDirectory();
        try
        {
            var model = CreateVoiceModel(root);
            using var library = new JsonPiperVoiceLibrary(Path.Combine(root, "voices.json"));
            var imported = await library.ImportAsync("voice", model, CancellationToken.None);
            Assert.True(imported.Success);

            var removed = await library.RemoveAsync(imported.Profile!.Id, CancellationToken.None);

            Assert.True(removed.Success);
            Assert.Empty(await library.ListAsync(CancellationToken.None));
            Assert.True(File.Exists(model));
            Assert.True(File.Exists(model + ".json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MalformedLibraryFailsClosedRatherThanDiscardingUserCatalog()
    {
        var root = CreateTempDirectory();
        try
        {
            var storePath = Path.Combine(root, "voices.json");
            await File.WriteAllTextAsync(storePath, "{broken");
            using var library = new JsonPiperVoiceLibrary(storePath);

            await Assert.ThrowsAsync<ArtasException>(() => library.ListAsync(CancellationToken.None));
            Assert.Equal("{broken", await File.ReadAllTextAsync(storePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-voice-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string CreateVoiceModel(string root)
    {
        var model = Path.Combine(root, "voice.onnx");
        File.WriteAllBytes(model, [1, 2, 3, 4]);
        File.WriteAllText(model + ".json", "{}");
        return model;
    }
}
