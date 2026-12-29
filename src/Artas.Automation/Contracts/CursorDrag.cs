namespace Artas.Automation.Contracts;

public sealed record CursorDrag(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    CursorButton Button);
