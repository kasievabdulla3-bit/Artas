using System.Windows.Input;
using Artas.Core.Security;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public sealed class QueuedCommandItemViewModel
{
    public QueuedCommandItemViewModel(Guid id, int position, string command, string trustedRootPath, Action<Guid> cancel)
    {
        PositionText = position.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";
        var safeCommand = SecretTextRedactor.Redact(command);
        var safeTrustedRootPath = SecretTextRedactor.Redact(trustedRootPath);
        CommandPreview = ExternalTextSanitizer.SanitizeSingleLine(safeCommand, 110);
        CommandToolTip = ExternalTextSanitizer.SanitizeSingleLine(safeCommand, 1000);
        TrustedRootPreview = string.IsNullOrWhiteSpace(trustedRootPath)
            ? "без доверенной папки"
            : "папка: " + ExternalTextSanitizer.SanitizeSingleLine(safeTrustedRootPath, 110);
        TrustedRootToolTip = string.IsNullOrWhiteSpace(trustedRootPath)
            ? TrustedRootPreview
            : "папка: " + ExternalTextSanitizer.SanitizeSingleLine(safeTrustedRootPath, 1000);
        CancelAccessibilityText = "Отменить команду " + position.ToString(System.Globalization.CultureInfo.InvariantCulture) + " из очереди: " + CommandToolTip;
        CancelCommand = new RelayCommand(() => cancel(id));
    }

    public string PositionText { get; }

    public string CommandPreview { get; }

    public string CommandToolTip { get; }

    public string TrustedRootPreview { get; }

    public string TrustedRootToolTip { get; }

    public string CancelAccessibilityText { get; }

    public ICommand CancelCommand { get; }
}
