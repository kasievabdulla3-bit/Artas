namespace Artas.Automation.Contracts;

public sealed record DisplayMonitorGeometry(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) =>
        x >= X && y >= Y && x < (long)X + Width && y < (long)Y + Height;

    public string Evidence =>
        X.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
        + Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + " "
        + Width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x"
        + Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
