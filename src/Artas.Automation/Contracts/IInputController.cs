namespace Artas.Automation.Contracts;

public interface IInputController
{
    bool IsInputInjectionAvailable { get; }

    Task MoveCursorAsync(int x, int y, CancellationToken cancellationToken);

    Task<CursorPosition> GetCursorPositionAsync(CancellationToken cancellationToken);

    Task ClickAsync(CursorAction action, CancellationToken cancellationToken);
    // Implementations must avoid pressing the button when the start move cannot be verified and must make a bounded best effort to release it after cancellation or failure.
    Task DragAsync(CursorDrag drag, CancellationToken cancellationToken);

    // Positive vertical delta is wheel-up and negative is wheel-down; positive horizontal delta is wheel-right and negative is wheel-left.
    Task ScrollAsync(int deltaX, int deltaY, CancellationToken cancellationToken);

    Task TypeTextAsync(string text, CancellationToken cancellationToken);

    Task PressKeysAsync(IReadOnlyList<string> canonicalKeys, CancellationToken cancellationToken);
}
