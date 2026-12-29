namespace Artas.Core.Audio;

public sealed record VoiceProviderDescriptor(
    VoiceProviderKind Kind,
    string Title,
    string Summary,
    string CapabilityNote,
    bool IsLocal,
    bool RequiresApiKey);

public sealed record VoiceCatalogItem(
    string Id,
    VoiceProviderKind Provider,
    string Name,
    string Description,
    string Language,
    string? Gender,
    string? PreviewUrl,
    string? SourceUrl,
    string? ArtifactId,
    string? Speaker,
    string? PublicOwnerId,
    bool Installed,
    bool Compatible = true,
    string? CompatibilityNote = null);

public sealed record InstalledVoiceProfile(
    string Id,
    VoiceProviderKind Provider,
    string Name,
    string? ArtifactId,
    string? Speaker,
    string? LocalPath,
    DateTimeOffset InstalledUtc);

public sealed record VoiceInstallProgress(
    bool Running,
    string Stage,
    string Detail,
    int Percent,
    string? VoiceId,
    string? Error);

public sealed record VoiceCenterSnapshot(
    VoiceProviderKind SelectedProvider,
    string ActiveVoiceId,
    string ActiveVoiceName,
    string StatusText,
    bool ElevenLabsKeyConfigured,
    bool FishAudioKeyConfigured,
    IReadOnlyList<VoiceProviderDescriptor> Providers,
    IReadOnlyList<InstalledVoiceProfile> InstalledVoices,
    VoiceInstallProgress Install, bool FishFree = false);

public sealed record VoiceOperationResult(bool Success, string Message);

public interface IVoiceCenter
{
    Task<VoiceOperationResult> FishBalanceAsync(CancellationToken cancellationToken);
    Task<VoiceOperationResult> SetFishFreeAsync(bool free, CancellationToken cancellationToken);
    Task<VoiceCenterSnapshot> GetSnapshotAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<VoiceCatalogItem>> SearchAsync(VoiceProviderKind provider, string query, CancellationToken cancellationToken);

    Task<VoiceOperationResult> SelectProviderAsync(VoiceProviderKind provider, CancellationToken cancellationToken);

    Task<VoiceOperationResult> InstallAsync(string voiceId, VoiceProviderKind provider, string? artifactId, string? speaker, string? publicOwnerId, string? name, CancellationToken cancellationToken);

    Task<VoiceOperationResult> SelectVoiceAsync(string voiceId, VoiceProviderKind provider, string? artifactId, string? speaker, string? name, CancellationToken cancellationToken);

    Task<VoiceOperationResult> PreviewVoiceAsync(string voiceId, VoiceProviderKind provider, CancellationToken cancellationToken);

    Task<VoiceOperationResult> SetApiKeyAsync(VoiceProviderKind provider, string apiKey, CancellationToken cancellationToken);

    Task<VoiceOperationResult> ClearApiKeyAsync(VoiceProviderKind provider, CancellationToken cancellationToken);
}
