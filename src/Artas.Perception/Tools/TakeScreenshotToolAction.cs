using System.Globalization;
using Artas.Core.Errors;
using Artas.Core.Tools;
using Artas.Perception.Contracts;

namespace Artas.Perception.Tools;

public sealed class TakeScreenshotToolAction(IScreenContextProvider provider, string? outputDirectory = null) : IToolAction
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    public ToolDefinition Definition { get; } = new("take_screenshot", "Capture the full screen once into the local Pictures/Screenshots folder.", ToolRiskLevel.LocalMutation, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!provider.IsCaptureAvailable)
        {
            return Task.FromResult(ToolValidationResult.Blocked(provider.CaptureUnavailableReason ?? "Screenshot capture is unavailable on this platform."));
        }

        return Task.FromResult(ToolValidationResult.Allowed());
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var consent = new ScreenCaptureConsent(ScreenCaptureScope.FullScreen, "user-command-full-screen", DateTimeOffset.UtcNow.AddMinutes(2));
            await using var session = await provider.StartCaptureAsync(consent, cancellationToken).ConfigureAwait(false);
            var png = await session.CapturePngAsync(cancellationToken).ConfigureAwait(false);
            if (png.Length < PngSignature.Length || !png.Span[..PngSignature.Length].SequenceEqual(PngSignature))
            {
                return ToolExecutionResult.Failed("Capture backend produced invalid image data; nothing was saved.");
            }

            var path = await SaveAtomicAsync(png, cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Скриншот сохранён локально.", $"Скриншот: {path}") with { OutputPaths = [path], OutputIsComplete = true };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArtasException or InvalidOperationException or InvalidDataException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            var message = ex is ArtasException artas ? artas.UserMessage : ex.Message;
            return ToolExecutionResult.Failed(message);
        }
    }

    private async Task<string> SaveAtomicAsync(ReadOnlyMemory<byte> png, CancellationToken cancellationToken)
    {
        var directory = outputDirectory ?? DefaultScreenshotDirectory();
        Directory.CreateDirectory(directory);
        var fileName = "artas_" + DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N")[..8] + ".png";
        var target = Path.Combine(directory, fileName);
        var temp = Path.Combine(directory, "." + fileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, png, cancellationToken).ConfigureAwait(false);

            File.Move(temp, target);
            return target;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static string DefaultScreenshotDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pictures = Path.Combine(home, "Pictures");
        var userDirs = Path.Combine(home, ".config", "user-dirs.dirs");
        try
        {
            if (File.Exists(userDirs))
            {
                foreach (var line in File.ReadLines(userDirs))
                {
                    if (!line.StartsWith("XDG_PICTURES_DIR=", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var value = line["XDG_PICTURES_DIR=".Length..].Trim().Trim('"');
                    value = value.Replace("${HOME}", home, StringComparison.Ordinal).Replace("$HOME", home, StringComparison.Ordinal);
                    if (Path.IsPathFullyQualified(value))
                    {
                        pictures = value;
                    }

                    break;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return Path.Combine(pictures, "Screenshots");
    }
}
