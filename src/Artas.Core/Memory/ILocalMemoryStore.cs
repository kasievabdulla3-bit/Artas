namespace Artas.Core.Memory;

public interface ILocalMemoryStore
{
    LocalMemorySnapshot Load();

    bool RememberTask(string objective, bool success, int steps, string route, IReadOnlyList<string> tools);

    bool RememberFact(string key, string value);

    bool UpdateFact(LocalMemoryFact expected, string value);

    bool ForgetFact(LocalMemoryFact expected);

    bool ForgetTask(LocalMemoryTask expected);

    bool Clear(LocalMemorySnapshot expected);

    string RelevantContext(string query, int limit = 5, int maxChars = 900);
}
