namespace Artas.Core.Clipboard;

public interface IClipboardService
{
    bool IsAvailable(out string? unavailableReason);

    Task<string?> GetTextAsync(CancellationToken cancellationToken);

    Task SetTextAsync(string text, CancellationToken cancellationToken);
}
