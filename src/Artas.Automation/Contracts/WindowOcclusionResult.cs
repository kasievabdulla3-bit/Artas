namespace Artas.Automation.Contracts;

public sealed record WindowOcclusionResult(bool IsAvailable, bool IsVisible, string? BlockingWindowEvidence, string? Diagnostic)
{
    public static WindowOcclusionResult Visible { get; } = new(true, true, null, null);

    public static WindowOcclusionResult Occluded(string evidence) => new(true, false, evidence, null);

    public static WindowOcclusionResult Unavailable(string diagnostic) => new(false, false, null, diagnostic);
}
