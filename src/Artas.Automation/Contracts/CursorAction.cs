namespace Artas.Automation.Contracts;

public sealed record CursorAction(
    int X,
    int Y,
    CursorButton Button,
    bool DoubleClick);
