namespace Artas.Execution.Models;

public sealed record PinnedModelArtifact(
    string Id,
    int Level,
    string Name,
    string Purpose,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256,
    double ParamsB,
    bool AlwaysInstall,
    double ActiveParamsB = 0,
    double MoeGpuWeightRatio = 0,
    int InstallMinRamMb = 0,
    int InstallMinCombinedMb = 0,
    IReadOnlyList<PinnedModelPart>? Parts = null,
    bool AutomaticSelection = true)
{
    public bool IsMultipart => Parts is { Count: > 1 };

    public bool IsMoe => ActiveParamsB > 0 && ActiveParamsB < ParamsB;

    public IReadOnlyList<PinnedModelPart> FileParts => Parts is { Count: > 0 }
        ? Parts
        : [new PinnedModelPart(FileName, Url, SizeBytes, Sha256)];

    public PinnedModelPart PrimaryPart => FileParts[0];

    public void ValidateDefinition()
    {
        ValidateText(Id, nameof(Id));
        ValidateText(Name, nameof(Name));
        ValidateText(FileName, nameof(FileName));
        if (!FileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Pinned model primary file must use a .gguf file name.");
        }

        ValidateUrl(Url);
        ValidateHash(Sha256);
        if (Level < 1 || ParamsB <= 0 || SizeBytes <= 0)
        {
            throw new ArgumentException("Pinned model level, parameter count and total size must be positive.");
        }

        if (ActiveParamsB < 0 || ActiveParamsB > ParamsB || MoeGpuWeightRatio is < 0 or > 1 || (IsMoe && MoeGpuWeightRatio <= 0))
        {
            throw new ArgumentException("Pinned MoE active-parameter and GPU-weight metadata is inconsistent.");
        }

        if (InstallMinRamMb < 0 || InstallMinCombinedMb < 0)
        {
            throw new ArgumentException("Pinned model installation memory gates cannot be negative.");
        }

        var parts = FileParts;
        if (parts.Count == 0 || parts.Count > 8)
        {
            throw new ArgumentException("Pinned model part count must be between 1 and 8.");
        }

        if (!string.Equals(parts[0].FileName, FileName, StringComparison.Ordinal)
            || !string.Equals(parts[0].Url, Url, StringComparison.Ordinal)
            || !string.Equals(parts[0].Sha256, Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Pinned multipart primary metadata must match the artifact primary file.");
        }

        long total = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            ValidateText(part.FileName, nameof(part.FileName));
            if (!part.FileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Pinned model parts must use .gguf file names.");
            }
            ValidateUrl(part.Url);
            ValidateHash(part.Sha256);
            if (part.SizeBytes <= 0 || !names.Add(part.FileName))
            {
                throw new ArgumentException("Pinned model part names must be distinct and sizes positive.");
            }

            total = checked(total + part.SizeBytes);
        }

        if (total != SizeBytes)
        {
            throw new ArgumentException("Pinned model total size must exactly equal the sum of its file parts.");
        }
    }

    private static void ValidateText(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 260 || value.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException("Pinned model metadata contains an unsafe or empty file/display value.", name);
        }
    }

    private static void ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Pinned model artifacts must use absolute HTTPS URLs.");
        }
    }

    private static void ValidateHash(string value)
    {
        if (value.Length != 64)
        {
            throw new ArgumentException("Pinned model SHA-256 metadata must be 64 hexadecimal characters.");
        }

        try
        {
            _ = Convert.FromHexString(value);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("Pinned model SHA-256 metadata must be hexadecimal.", ex);
        }
    }
}
