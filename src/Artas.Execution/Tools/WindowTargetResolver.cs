using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;

namespace Artas.Execution.Tools;

internal static class WindowTargetResolver
{
    public static bool TryResolveByTitle(IReadOnlyList<WindowInfo> windows, string title, out WindowInfo? window, out string? error)
    {
        window = null;
        var matches = FindByTitle(windows, title, out error);
        if (matches.Length == 0)
        {
            return false;
        }

        var activeMatches = matches.Where(candidate => candidate.IsActive).ToArray();
        window = activeMatches.Length == 1 ? activeMatches[0] : matches[0];
        return true;
    }

    internal static WindowInfo[] FindByTitle(IReadOnlyList<WindowInfo> windows, string title, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200 || title.Any(char.IsControl))
        {
            error = "Window title must be 1-200 visible characters.";
            return [];
        }

        var exact = windows
            .Where(candidate => string.Equals(candidate.Title, title, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (exact.Length != 0)
        {
            return exact;
        }

        var containing = windows
            .Where(candidate => candidate.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (containing.Length != 0)
        {
            return containing;
        }

        var normalizedQueries = Artas.Execution.Applications.ApplicationCatalog.QueryCandidates(title);
        var processMatches = normalizedQueries.Count == 0
            ? []
            : windows
                .Where(candidate => candidate.ProcessName is { Length: > 0 } processName && normalizedQueries.Any(normalizedQuery => NormalizeProcessQuery(processName).Contains(normalizedQuery, StringComparison.Ordinal)))
                .ToArray();
        if (processMatches.Length != 0)
        {
            return processMatches;
        }

        error = $"No native window title or process matches '{title}'.";
        return [];
    }

    public static bool TryResolveTrackedExternal(IForegroundWindowTracker tracker, IReadOnlyList<WindowInfo> windows, out WindowInfo? window, out string? error)
    {
        window = null;
        error = null;
        var tracked = tracker.LastExternalWindow;
        if (tracked is null)
        {
            error = tracker.UnavailableReason ?? "No external foreground window has been observed yet.";
            return false;
        }

        window = windows.FirstOrDefault(candidate => string.Equals(candidate.Id, tracked.Id, StringComparison.Ordinal));
        if (window is null)
        {
            error = $"The last external foreground window '{tracked.Title}' no longer exists.";
            return false;
        }

        return true;
    }

    private static string NormalizeProcessQuery(string value) =>
        new(value.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).Take(80).ToArray());

    public static string OperationFingerprint(string operation, WindowInfo window) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(operation + "|" + window.Id + "|" + window.Desktop.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + window.Host + "|" + (window.ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown") + "|" + window.Title)));
}
