namespace Artas.Presentation.Services;

public interface IAppearanceSettingsController
{
    void ApplyAppearance(string accent, string gray, string corner, string density);

    bool TryApplyCustomAccent(string accentHex);
}
