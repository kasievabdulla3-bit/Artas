using Artas.Infrastructure.Audio;
using Xunit;

namespace Artas.Core.Tests.Audio;

public sealed class VoiceRuntimeTests
{
    [Fact]
    public void ValidateModelDownloadRejectsIncompleteRussianKokoroArtifact()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-voice-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "ru_g2p.py"), string.Empty);
            var error = Assert.Throws<InvalidOperationException>(() => VoicePythonRuntime.ValidateModelDownload("kokoro", "zaakirio/kokoro-ru", root));
            Assert.Contains("kokoro-config.json", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ValidateModelDownloadAcceptsCompleteRussianKokoroArtifact()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-voice-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "voices"));
        Directory.CreateDirectory(Path.Combine(root, "espeak-data"));
        try
        {
            foreach (var file in new[] { "ru_g2p.py", "kokoro-config.json", "kokoro-ru-v2-base.pth", "voices/sveta.pt", "voices/masha.pt", "voices/dima.pt" })
                File.WriteAllText(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)), "test");
            VoicePythonRuntime.ValidateModelDownload("kokoro", "zaakirio/kokoro-ru", root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RepositoryValidationRejectsTraversalAndUnknownEngines()
    {
        Assert.Throws<InvalidOperationException>(() => VoicePythonRuntime.ValidateRepository("kokoro", "../bad"));
        Assert.Throws<InvalidOperationException>(() => VoicePythonRuntime.ValidateRepository("unknown", "hexgrad/Kokoro-82M"));
    }
}
