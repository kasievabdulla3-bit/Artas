namespace Artas.Core.Workspace;

public static class WorkspaceTextWriteNormalizer
{
    public static string PreserveUniformCrlf(string original, string edited)
    {
        var withoutCrlf = original.Replace("\r\n", string.Empty, StringComparison.Ordinal);
        if (!original.Contains("\r\n", StringComparison.Ordinal) || withoutCrlf.Contains('\n', StringComparison.Ordinal))
        {
            return edited;
        }

        return edited.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);
    }
}
