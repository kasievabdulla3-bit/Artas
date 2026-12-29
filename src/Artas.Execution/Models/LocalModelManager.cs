using Artas.Core.Hardware;
using Artas.Execution.Contracts;

namespace Artas.Execution.Models;

public sealed class LocalModelManager : ILocalModelManager
{
    private readonly PinnedModelDownloadService _downloads;
    private readonly HardwareSnapshot _hardware;
    private readonly IReadOnlyList<PinnedModelArtifact> _catalog;
    private readonly PinnedModelArtifact? _recommendedArtifact;

    public LocalModelManager(PinnedModelDownloadService downloads, HardwareSnapshot hardware, IReadOnlyList<PinnedModelArtifact>? catalog = null, PinnedModelArtifact? recommendedArtifact = null)
    {
        _downloads = downloads ?? throw new ArgumentNullException(nameof(downloads));
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _catalog = catalog is { Count: > 0 } ? catalog : PinnedModelCatalog.All;
        _recommendedArtifact = recommendedArtifact;
    }

    public LocalModelCatalogSnapshot GetCatalog()
    {
        var download = _downloads.Snapshot;
        var ready = _downloads.ReadyModels().ToDictionary(item => item.Artifact.Id, item => item.Path, StringComparer.Ordinal);
        var recommended = RecommendedArtifact();
        var items = _catalog.Select(artifact => ItemFor(artifact, recommended.Id, download, ready)).ToArray();
        return new LocalModelCatalogSnapshot(
            items,
            recommended.Id,
            download.Status == ModelDownloadStatus.Running ? download.ModelId : string.Empty,
            download.Status == ModelDownloadStatus.Running,
            download.Message,
            _hardware.RamTotalMb,
            _hardware.RamAvailableMb,
            _hardware.TotalVramMb,
            _hardware.DiskFreeMb);
    }

    public LocalModelMutationResult Install(string artifactId)
    {
        var artifact = FindArtifact(artifactId);
        if (artifact is null)
        {
            return new LocalModelMutationResult(false, false, false, false, artifactId.Trim(), "Неизвестная pinned GGUF модель; выберите точную модель из каталога.");
        }

        if (_downloads.ReadyModels().Any(item => item.Artifact.Id == artifact.Id))
        {
            return new LocalModelMutationResult(true, false, true, false, artifact.Id, "Модель уже установлена и проверена.");
        }

        var download = _downloads.Snapshot;
        if (download.Status == ModelDownloadStatus.Running)
        {
            var same = string.Equals(download.ModelId, artifact.Id, StringComparison.Ordinal);
            return new LocalModelMutationResult(same, false, false, true, artifact.Id,
                same ? "Эта модель уже загружается." : "Другая модель уже загружается; дождитесь завершения или остановите текущую загрузку.");
        }

        var started = _downloads.EnsureArtifactStarted(artifact.Id, userInitiated: true);
        return started
            ? new LocalModelMutationResult(true, true, false, false, artifact.Id, "Загрузка и проверка pinned GGUF модели запущена.")
            : new LocalModelMutationResult(true, false, false, false, artifact.Id, "Загрузка не запущена: модель уже проверена или временно заблокирована после ошибки; повторите позже.");
    }

    public LocalModelMutationResult InstallRecommended() => Install(RecommendedArtifact().Id);

    public LocalModelMutationResult CancelDownload()
    {
        var download = _downloads.Snapshot;
        if (download.Status != ModelDownloadStatus.Running)
        {
            return new LocalModelMutationResult(true, false, false, false, string.Empty, "Сейчас нет активной загрузки модели.");
        }

        _downloads.Cancel();
        return new LocalModelMutationResult(true, false, false, false, download.ModelId, "Остановка загрузки запрошена; частичные файлы сохраняются для безопасного продолжения.");
    }

    private LocalModelCatalogItem ItemFor(PinnedModelArtifact artifact, string recommendedId, ModelDownloadSnapshot download, Dictionary<string, string> ready)
    {
        var evidence = FileEvidence(artifact);
        var isDownloading = download.Status == ModelDownloadStatus.Running && string.Equals(download.ModelId, artifact.Id, StringComparison.Ordinal);
        var hasError = download.Status == ModelDownloadStatus.Error && string.Equals(download.ModelId, artifact.Id, StringComparison.Ordinal);
        var validated = ready.TryGetValue(artifact.Id, out var readyPath);
        var installState = isDownloading
            ? "downloading"
            : hasError
                ? "error"
                : evidence.Incomplete
                    ? "incomplete"
                    : validated
                        ? "ready"
                        : evidence is { AllPartsPresent: true, AllSizesMatch: true }
                            ? "installed-unverified"
                            : evidence.AnyPartsPresent || evidence.PrimaryPresent
                                ? "invalid-or-incomplete"
                                : "not-installed";
        var (fit, fitWarning) = EvaluateFit(artifact);
        return new LocalModelCatalogItem(
            artifact.Id,
            artifact.Name,
            artifact.Purpose,
            artifact.FileName,
            artifact.SizeBytes,
            artifact.ParamsB,
            artifact.ActiveParamsB,
            artifact.IsMoe,
            artifact.AutomaticSelection,
            artifact.Level,
            string.Equals(artifact.Id, recommendedId, StringComparison.Ordinal),
            evidence.PrimaryPresent,
            evidence.AllPartsPresent && evidence.AllSizesMatch,
            validated,
            evidence.Incomplete,
            evidence.MissingParts,
            validated ? readyPath : evidence.PrimaryPath,
            installState,
            isDownloading,
            isDownloading ? download.DownloadedBytes : 0,
            isDownloading || hasError ? download.Message : string.Empty,
            fit,
            fitWarning,
            DiskSpaceLikelySufficient(artifact));
    }

    private (bool PrimaryPresent, bool AnyPartsPresent, bool AllPartsPresent, bool AllSizesMatch, bool Incomplete, int MissingParts, string? PrimaryPath) FileEvidence(PinnedModelArtifact artifact)
    {
        var present = 0;
        var missing = 0;
        var allSizes = true;
        string? primaryPath = null;
        foreach (var part in artifact.FileParts)
        {
            var path = Path.Combine(_downloads.ModelsDirectory, part.FileName);
            if (string.Equals(part.FileName, artifact.FileName, StringComparison.OrdinalIgnoreCase))
            {
                primaryPath = File.Exists(path) ? path : null;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    present++;
                    if (info.Length != part.SizeBytes)
                    {
                        allSizes = false;
                    }
                }
                else
                {
                    missing++;
                    allSizes = false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                missing++;
                allSizes = false;
            }
        }

        var any = present != 0;
        return (primaryPath is not null, any, missing == 0, missing == 0 && allSizes, any && missing != 0, missing, primaryPath);
    }

    private (string Fit, string Warning) EvaluateFit(PinnedModelArtifact artifact)
    {
        var requirementMb = Math.Max(1, artifact.SizeBytes / 1024 / 1024);
        var available = _hardware.RamAvailableMb ?? _hardware.RamTotalMb;
        var hostBudget = Math.Max(0, available - 2500) * 0.82;
        var vramBudget = _hardware.TotalVramMb > 0 && !_hardware.GpuPressure && !_hardware.MemoryPressure
            ? _hardware.TotalVramMb * 0.72
            : 0.0;
        var combinedBudget = hostBudget + vramBudget;
        var memoryGatesPassed = _hardware.RamTotalMb >= artifact.InstallMinRamMb
            && _hardware.RamTotalMb + Math.Max(0, _hardware.TotalVramMb) >= artifact.InstallMinCombinedMb;
        string fit;
        string warning;
        if (!memoryGatesPassed || requirementMb > combinedBudget)
        {
            fit = "does-not-fit";
            warning = "не помещается в консервативный бюджет памяти этой системы; не выбирайте её без осознанной ручной настройки";
        }
        else if (PinnedModelCatalog.FitsArtifact(artifact, _hardware))
        {
            fit = "fits";
            warning = "должна помещаться и работать в консервативном бюджете памяти";
        }
        else
        {
            fit = "partial";
            warning = "не помещается полностью в быстрый memory budget; возможна частичная или CPU offload работа с заметной латентностью";
        }

        if (!DiskSpaceLikelySufficient(artifact))
        {
            warning += "; на диске может не хватить места для загрузки";
        }

        return (fit, warning);
    }

    private bool DiskSpaceLikelySufficient(PinnedModelArtifact artifact)
    {
        var requiredMb = artifact.SizeBytes / 1024 / 1024 + 1024;
        return _hardware.DiskFreeMb <= 0 || _hardware.DiskFreeMb >= requiredMb;
    }

    private PinnedModelArtifact RecommendedArtifact() =>
        _recommendedArtifact is not null && _catalog.Any(artifact => string.Equals(artifact.Id, _recommendedArtifact.Id, StringComparison.Ordinal))
            ? _recommendedArtifact
            : PinnedModelCatalog.RecommendedArtifact(_hardware);

    private PinnedModelArtifact? FindArtifact(string artifactId) =>
        _catalog.FirstOrDefault(artifact => string.Equals(artifact.Id, artifactId.Trim(), StringComparison.Ordinal));
}
