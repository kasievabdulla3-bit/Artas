using System.Globalization;

namespace Artas.Core.Formatting;

public static class ByteSizeFormatter
{
    public static string Format(long size) => size switch
    {
        >= 1024L * 1024 * 1024 => (size / 1024d / 1024 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1024L * 1024 => (size / 1024d / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        >= 1024 => (size / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => size + " B",
    };
}
