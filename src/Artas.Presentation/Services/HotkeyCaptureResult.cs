namespace Artas.Presentation.Services;

public sealed record HotkeyCaptureResult(string? SpecText, string? Error, bool IsCancellation)
{
    public static HotkeyCaptureResult Captured(string specText) => new(specText, null, false);

    public static HotkeyCaptureResult Invalid(string error) => new(null, error, false);

    public static HotkeyCaptureResult Cancelled() => new(null, null, true);
}
