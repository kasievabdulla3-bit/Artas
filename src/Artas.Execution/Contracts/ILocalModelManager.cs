namespace Artas.Execution.Contracts;

public interface ILocalModelManager
{
    LocalModelCatalogSnapshot GetCatalog();

    LocalModelMutationResult Install(string artifactId);

    LocalModelMutationResult InstallRecommended();

    LocalModelMutationResult CancelDownload();
}

public sealed record LocalModelCatalogSnapshot(
    IReadOnlyList<LocalModelCatalogItem> Items,
    string RecommendedModelId,
    string ActiveDownloadModelId,
    bool DownloadRunning,
    string DownloadMessage,
    long RamTotalMb,
    long? RamAvailableMb,
    long TotalVramMb,
    long DiskFreeMb);

public sealed record LocalModelCatalogItem(
    string Id,
    string Name,
    string Purpose,
    string FileName,
    long SizeBytes,
    double ParamsB,
    double ActiveParamsB,
    bool IsMoe,
    bool AutomaticSelection,
    int Level,
    bool Recommended,
    bool FilePresent,
    bool SizeMatches,
    bool ValidatedReady,
    bool Incomplete,
    int MissingParts,
    string? Path,
    string InstallState,
    bool Downloading,
    long DownloadedBytes,
    string DownloadMessage,
    string Fit,
    string FitWarning,
    bool DiskSpaceLikelySufficient);

public sealed record LocalModelMutationResult(
    bool Accepted,
    bool Started,
    bool AlreadyReady,
    bool Busy,
    string ModelId,
    string Message);
