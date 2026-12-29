using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Perception.Contracts;
using Artas.Perception.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ScreenshotToolTests : IDisposable
{
    private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "artas-screenshot-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ScreenshotIsSavedLocallyWithBoundedExplicitConsent()
    {
        var provider = new FakeScreenContextProvider(TinyPng);
        var action = new TakeScreenshotToolAction(provider, _directory);
        var before = DateTimeOffset.UtcNow;

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var file = Assert.Single(Directory.GetFiles(_directory, "*.png"));
        Assert.Equal(TinyPng, await File.ReadAllBytesAsync(file));
        Assert.Equal(ScreenCaptureScope.FullScreen, provider.Consent?.Scope);
        Assert.True(provider.Consent?.ExpiresAtUtc > before);
        Assert.True(provider.Consent?.ExpiresAtUtc <= before.AddMinutes(3));
        Assert.Contains("Скриншот сохранён", result.Message);
        Assert.Equal([file], result.OutputPaths);
    }

    [Fact]
    public async Task InvalidCaptureBytesAreNotSaved()
    {
        var provider = new FakeScreenContextProvider([1, 2, 3]);
        var action = new TakeScreenshotToolAction(provider, _directory);

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.False(Directory.Exists(_directory) && Directory.GetFiles(_directory, "*.png").Length != 0);
    }

    [Fact]
    public async Task UnavailableCaptureIsBlockedBeforeExecution()
    {
        var provider = new FakeScreenContextProvider(TinyPng, available: false);

        var validation = await new TakeScreenshotToolAction(provider, _directory).ValidateAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Contains("Wayland", validation.Explanation);
    }

    private static ToolExecutionRequest Request() =>
        new(new FastIntent("take_screenshot", new Dictionary<string, object?>(), .99), null, null);

    private sealed class FakeScreenContextProvider(byte[] bytes, bool available = true) : IScreenContextProvider
    {
        public ScreenCaptureConsent? Consent { get; private set; }

        public bool IsCaptureAvailable => available;

        public string? CaptureUnavailableReason => available ? null : "Wayland portal capture unavailable";

        public Task<IScreenCaptureSession> StartCaptureAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken)
        {
            Consent = consent;
            return Task.FromResult<IScreenCaptureSession>(new FakeSession(consent, bytes));
        }
    }

    private sealed class FakeSession(ScreenCaptureConsent consent, byte[] bytes) : IScreenCaptureSession
    {
        public ScreenCaptureConsent Consent { get; } = consent;

        public Task<ReadOnlyMemory<byte>> CapturePngAsync(CancellationToken cancellationToken) => Task.FromResult<ReadOnlyMemory<byte>>(bytes);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
