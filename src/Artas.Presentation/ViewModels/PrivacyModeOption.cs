namespace Artas.Presentation.ViewModels;

public sealed record PrivacyModeOption(string Value, string Label)
{
    public override string ToString() => Label;
}
