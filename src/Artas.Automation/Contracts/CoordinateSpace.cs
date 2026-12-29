namespace Artas.Automation.Contracts;

public sealed record CoordinateSpace
{
    public CoordinateSpace(IEnumerable<DisplayMonitorGeometry> monitors, string source)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        Monitors = monitors
            .Where(monitor => monitor.Width > 0 && monitor.Height > 0)
            .Distinct()
            .OrderBy(monitor => monitor.X)
            .ThenBy(monitor => monitor.Y)
            .ThenBy(monitor => monitor.Width)
            .ThenBy(monitor => monitor.Height)
            .ToArray();
        Source = source;
    }

    public IReadOnlyList<DisplayMonitorGeometry> Monitors { get; }

    public string Source { get; }

    public string DisplayEvidence =>
        Monitors.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + (Monitors.Count == 1 ? " monitor [" : " monitors [")
        + string.Join("; ", Monitors.Select(monitor => monitor.Evidence)) + "]";

    public string CanonicalEvidence =>
        "coordinate-space-v1|" + Source + "|" + string.Join(";", Monitors.Select(monitor =>
            monitor.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
            + monitor.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
            + monitor.Width.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
            + monitor.Height.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public DisplayMonitorGeometry? FindContaining(int x, int y) =>
        Monitors.FirstOrDefault(monitor => monitor.Contains(x, y));
}
