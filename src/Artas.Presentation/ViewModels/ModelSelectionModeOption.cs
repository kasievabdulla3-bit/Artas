namespace Artas.Presentation.ViewModels;

public sealed record ModelSelectionModeOption(string Value, string Label)
{
    public override string ToString() => Label;
}
