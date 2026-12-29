using Artas.Execution.Contracts;

namespace Artas.UI.Tests;

public sealed class FakeLocalModelManager : ILocalModelManager
{
    public int InstallCount { get; private set; }
    public int InstallRecommendedCount { get; private set; }
    public int CancelCount { get; private set; }
    public string? LastInstallId { get; private set; }

    public LocalModelCatalogSnapshot GetCatalog() => new(
        [
            new LocalModelCatalogItem(
                "qwen35-4b-q4km",
                "Qwen3.5 4B Instruct Q4_K_M",
                "balanced",
                "Qwen3.5-4B_Q4_K_M.gguf",
                2740937888,
                4.0,
                0,
                false,
                true,
                3,
                true,
                false,
                false,
                false,
                false,
                0,
                null,
                "not-installed",
                false,
                0,
                string.Empty,
                "fits",
                "fits conservative memory budget",
                true),
        ],
        "qwen35-4b-q4km",
        string.Empty,
        false,
        string.Empty,
        32768,
        30000,
        0,
        100000);

    public LocalModelMutationResult Install(string artifactId)
    {
        InstallCount++;
        LastInstallId = artifactId;
        return new LocalModelMutationResult(true, true, false, false, artifactId, "started");
    }

    public LocalModelMutationResult InstallRecommended()
    {
        InstallRecommendedCount++;
        return new LocalModelMutationResult(true, true, false, false, "qwen35-4b-q4km", "started");
    }

    public LocalModelMutationResult CancelDownload()
    {
        CancelCount++;
        return new LocalModelMutationResult(true, false, false, false, "qwen35-4b-q4km", "cancel requested");
    }
}
