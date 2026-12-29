namespace Artas.Core.Tasks;

public interface ITaskHistoryStore : ITaskHistoryReader
{
    string CurrentFingerprint();

    bool ClearIfUnchanged(string expectedFingerprint);
}
