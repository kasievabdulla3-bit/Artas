using Artas.Execution.Contracts;
using Artas.Presentation.ViewModels;

namespace Artas.Engine;

internal sealed class DesktopModelBridge(ILocalModelManager? models)
{
    public object Capability() => new
    {
        available = models is not null,
        startupAutomaticModelDownloads = false,
        automaticRuntimeDownloadSeparate = true,
        userInitiatedCatalogDownloads = models is not null,
        recommendedSystemFitInstall = models is not null,
        cancelActiveDownload = models is not null,
        parallelModelDownloads = false,
        resumablePinnedDownloads = true,
        exactSha256Validation = true,
        arbitraryUrlDownloads = false,
        fitWarnings = "conservative-hardware-estimate-not-runtime-performance-proof",
        deviceWideGgufScan = true,
        deviceScanUserInitiated = true,
        deviceScanBounded = "30s-depth8-20000dirs-512candidates-not-complete-index",
        deviceScanOutcomeMetadata = true,
        mutableCatalog = false,
    };

    public object Catalog()
    {
        var snapshot = Require().GetCatalog();
        return new
        {
            snapshot.RecommendedModelId,
            snapshot.ActiveDownloadModelId,
            snapshot.DownloadRunning,
            snapshot.DownloadMessage,
            hardware = new
            {
                snapshot.RamTotalMb,
                snapshot.RamAvailableMb,
                snapshot.TotalVramMb,
                snapshot.DiskFreeMb,
            },
            items = snapshot.Items.Select(item => new
            {
                item.Id,
                item.Name,
                item.Purpose,
                item.FileName,
                item.SizeBytes,
                item.ParamsB,
                item.ActiveParamsB,
                item.IsMoe,
                item.AutomaticSelection,
                item.Level,
                item.Recommended,
                item.FilePresent,
                item.SizeMatches,
                item.ValidatedReady,
                item.Incomplete,
                item.MissingParts,
                item.Path,
                item.InstallState,
                item.Downloading,
                item.DownloadedBytes,
                item.DownloadMessage,
                item.Fit,
                item.FitWarning,
                item.DiskSpaceLikelySufficient,
            }).ToArray(),
        };
    }

    public object Install(string id) => Result(Require().Install(id));

    public object InstallRecommended() => Result(Require().InstallRecommended());

    public object CancelDownload() => Result(Require().CancelDownload());


    public static object Selection(MainWindowViewModel vm) => new
    {
        mode = vm.IsManualModelSelection ? "manual" : "auto",
        mainPath = vm.ModelPathDraft,
        fastEnabled = vm.FastModelEnabled,
        fastPath = vm.FastModelPathDraft,
        description = vm.ModelRoutingDescription,
        appliesImmediately = true,
        persistsToConfig = true,
        manualSelectionAuthoritative = true,
        automaticFastLaneMinParamsB = 2.0,
        automaticStructuredFastLaneMinParamsB = 3.0,
        automaticFastLaneModels = "2B-or-4B-class-and-larger-validated-pinned-models",
        manualFastPathMayBeOutsideCatalog = true,
    };

    public static async Task<object> SelectAsync(MainWindowViewModel vm, string mode, string mainPath, string fastPath, bool fastEnabled)
    {
        if (mode is not ("auto" or "manual"))
        {
            throw new InvalidOperationException("Режим модели должен быть auto или manual.");
        }

        var previousMode = vm.SelectedModelSelectionMode;
        var previousMainPath = vm.ModelPathDraft;
        var previousFastPath = vm.FastModelPathDraft;
        var previousFastEnabled = vm.FastModelEnabled;
        var option = vm.ModelSelectionModeOptions.FirstOrDefault(item => item.Value == mode)
            ?? throw new InvalidOperationException("Режим модели недоступен в runtime.");
        vm.SelectedModelSelectionMode = option;
        vm.ModelPathDraft = mainPath.Trim();
        vm.FastModelPathDraft = fastPath.Trim();
        vm.FastModelEnabled = fastEnabled;
        if (!vm.ApplyModelRoutingCommand.CanExecute(null))
        {
            throw new InvalidOperationException("Изменение модели сейчас недоступно.");
        }

        await vm.ApplyModelRoutingCommand.ExecuteAsync(null).ConfigureAwait(true);
        var state = Selection(vm);
        var appliedMode = vm.IsManualModelSelection ? "manual" : "auto";
        var expectedMainPath = mode == "manual" ? CanonicalPathOrInput(mainPath) : string.Empty;
        var expectedFastPath = CanonicalPathOrInput(fastPath);
        var applied = vm.ModelRoutingApplySucceeded
            && appliedMode == mode
            && string.Equals(vm.ModelPathDraft, expectedMainPath, StringComparison.Ordinal)
            && string.Equals(vm.FastModelPathDraft, expectedFastPath, StringComparison.Ordinal)
            && vm.FastModelEnabled == fastEnabled;
        if (!applied)
        {
            var error = vm.StatusText;
            vm.SelectedModelSelectionMode = previousMode;
            vm.ModelPathDraft = previousMainPath;
            vm.FastModelPathDraft = previousFastPath;
            vm.FastModelEnabled = previousFastEnabled;
            throw new InvalidOperationException(error.Length == 0 ? "Настройки моделей не применены." : error);
        }

        return new
        {
            applied = true,
            vm.StatusText,
            selection = state,
        };
    }

    private static string CanonicalPathOrInput(string path)
    {
        if (path.Trim().Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private static object Result(LocalModelMutationResult result) => new
    {
        result.Accepted,
        result.Started,
        result.AlreadyReady,
        result.Busy,
        result.ModelId,
        result.Message,
    };

    private ILocalModelManager Require() => models ?? throw new InvalidOperationException("Backend управления локальными моделями недоступен.");
}
