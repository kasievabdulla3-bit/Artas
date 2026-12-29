namespace Artas.Perception.Contracts;

public sealed record ScreenCaptureConsent(
    ScreenCaptureScope Scope,
    string TargetDescription,
    DateTimeOffset ExpiresAtUtc)
{
    public ScreenCaptureRegion? Region { get; init; }
}
