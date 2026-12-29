using System.Security.Cryptography;
using System.Text;

namespace Artas.Core.Memory;

public static class LocalMemoryFingerprint
{
    public static string ForFact(LocalMemoryFact fact)
    {
        var builder = new StringBuilder();
        AppendField(builder, fact.Key);
        AppendField(builder, fact.Value);
        AppendField(builder, fact.SavedAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Hash(builder);
    }

    public static string ForTask(LocalMemoryTask task)
    {
        var builder = new StringBuilder();
        AppendTask(builder, task);
        return Hash(builder);
    }

    public static string ForSnapshot(LocalMemorySnapshot snapshot)
    {
        var builder = new StringBuilder();
        AppendField(builder, snapshot.IsCorrupt ? "corrupt" : "valid");
        if (snapshot.IsCorrupt)
        {
            AppendField(builder, snapshot.CorruptContentFingerprint ?? string.Empty);
        }

        foreach (var fact in snapshot.Facts.Values.OrderBy(fact => fact.Key, StringComparer.Ordinal))
        {
            AppendField(builder, "f");
            AppendField(builder, fact.Key);
            AppendField(builder, fact.Value);
            AppendField(builder, fact.SavedAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        foreach (var task in snapshot.Tasks)
        {
            AppendTask(builder, task);
        }

        return Hash(builder);
    }

    private static void AppendTask(StringBuilder builder, LocalMemoryTask task)
    {
        AppendField(builder, "t");
        AppendField(builder, task.Objective);
        AppendField(builder, task.Success ? "1" : "0");
        AppendField(builder, task.Steps.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AppendField(builder, task.Route);
        AppendField(builder, string.Join(',', task.Tools));
        AppendField(builder, task.SavedAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void AppendField(StringBuilder builder, string value) => builder.Append(value.Length).Append(':').Append(value).Append(';');

    private static string Hash(StringBuilder builder) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
}
