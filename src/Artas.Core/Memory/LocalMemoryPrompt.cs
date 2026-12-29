namespace Artas.Core.Memory;

public static class LocalMemoryPrompt
{
    public static string NeutralizeDelimiters(string memoryContext) =>
        memoryContext.Replace("<", "＜", StringComparison.Ordinal).Replace(">", "＞", StringComparison.Ordinal);
}
