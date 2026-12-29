using System.Text;

namespace Artas.Execution.Tools;

internal static class RtfDocumentWriter
{
    public static void Write(string path, string content)
    {
        var payload = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Calibri;}}\n\\f0\\fs22\n" + Escape(content) + "\n}";
        File.WriteAllText(path, payload, Encoding.ASCII);
    }

    private static string Escape(string content)
    {
        var output = new StringBuilder(content.Length + 32);
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (lineIndex != 0)
            {
                output.Append("\\par\n");
            }

            foreach (var character in lines[lineIndex])
            {
                if (character == '\t')
                {
                    output.Append("\\tab ");
                }
                else if (character is '\\' or '{' or '}')
                {
                    output.Append('\\').Append(character);
                }
                else if (character < 128)
                {
                    output.Append(character);
                }
                else
                {
                    AppendUnicode(output, character);
                }
            }
        }

        return output.ToString();
    }

    private static void AppendUnicode(StringBuilder output, char character)
    {
        output.Append("\\u").Append(character < 0x8000 ? character : character - 0x10000).Append('?');
    }
}
