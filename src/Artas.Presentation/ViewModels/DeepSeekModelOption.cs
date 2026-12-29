namespace Artas.Presentation.ViewModels;

public sealed record DeepSeekModelOption(string Value, string Label)
{
    public override string ToString() => Label;
}
