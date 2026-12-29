namespace Artas.Core.Tasks;

public interface ITaskHistoryReader
{
    TaskHistorySnapshot ReadRecent(int limit);
}
