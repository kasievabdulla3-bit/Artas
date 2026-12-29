using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Artas.Core.Audio;
using Artas.Infrastructure.Audio;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SoundCuePlayerTests
{
    [Fact]
    public async Task WarmAsync_GeneratesDeterministicValidWavCues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-sound-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var player = new PlatformSoundCuePlayer(directory);
            await player.WarmAsync();

            var files = Directory.GetFiles(directory, "*.wav");
            Assert.Equal(5, files.Length);
            foreach (var file in files)
            {
                var bytes = await File.ReadAllBytesAsync(file);
                Assert.True(bytes.Length > 44);
                Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
                Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
                Assert.Equal("fmt ", Encoding.ASCII.GetString(bytes, 12, 4));
                Assert.Equal("data", Encoding.ASCII.GetString(bytes, 36, 4));
                Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
                Assert.Equal(44100, BitConverter.ToInt32(bytes, 24));
                Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
                var dataLength = BitConverter.ToInt32(bytes, 40);
                Assert.Equal(bytes.Length - 44, dataLength);
                var seconds = dataLength / 2.0 / 44100;
                Assert.InRange(seconds, 0.1, 0.6);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("ready", "01cd8cb7aa466b3a24ad9468039aca2f04a5988d3a7891fa3a0f961fac040939")]
    [InlineData("done", "d90548fe22d5cbfcf9a03a1a16113ddfcf2ee6378d4d2cc4cf693665c8385b27")]
    [InlineData("error", "7d5cbfb4ccaba7272566f7d2d922b9ec2c2e9a993d418746a20626df384b5a7c")]
    public async Task WarmAsync_MatchesExpectedWaveformBytes(string cue, string expectedHash)
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-sound-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var player = new PlatformSoundCuePlayer(directory);
            await player.WarmAsync();

            var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, cue + "-v1.wav"));
            Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void PlayerEnvironment_RemovesSecretShapedVariables()
    {
        var startInfo = new ProcessStartInfo("/bin/true");
        startInfo.Environment["PATH"] = "/usr/bin";
        startInfo.Environment["ARTAS_DEEPSEEK_API_KEY"] = "dummy-test-value";
        startInfo.Environment["GITHUB_TOKEN"] = "dummy-test-value";
        startInfo.Environment["ORDINARY_SETTING"] = "kept";

        PlatformSoundCuePlayer.ScrubSecretEnvironment(startInfo);

        Assert.False(startInfo.Environment.ContainsKey("ARTAS_DEEPSEEK_API_KEY"));
        Assert.False(startInfo.Environment.ContainsKey("GITHUB_TOKEN"));
        Assert.Equal("/usr/bin", startInfo.Environment["PATH"]);
        Assert.Equal("kept", startInfo.Environment["ORDINARY_SETTING"]);
    }

    [Fact]
    public async Task WarmAsync_PreservesExistingVersionedCueBytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-sound-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var player = new PlatformSoundCuePlayer(directory);
            await player.WarmAsync();
            var path = Directory.GetFiles(directory, "done-*.wav").Single();
            var original = await File.ReadAllBytesAsync(path);
            var corrupted = original.ToArray();
            corrupted[100] ^= 0x5A;
            await File.WriteAllBytesAsync(path, corrupted);

            await player.WarmAsync();
            Assert.Equal(corrupted, await File.ReadAllBytesAsync(path));
            Assert.NotEqual(original, corrupted);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
