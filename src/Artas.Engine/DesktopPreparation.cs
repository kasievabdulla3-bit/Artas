using Artas.Core.Audio;

namespace Artas.Engine;

/// <summary>First-run assets only. Language model downloads remain explicit catalog actions.</summary>
internal sealed class DesktopPreparation(
    ISpeechRecognitionModelStore speech, DesktopModels models, Func<Task> installRuntime)
{
    private Task<bool>? voiceCheck;
    private Task? runtime;

    public void Start()
    {
        if (runtime is null || runtime.IsCompleted && !models.RuntimeReady)
        {
            runtime = Task.Run(installRuntime);
        }
        if (voiceCheck is null || voiceCheck.IsFaulted || voiceCheck.IsCompleted && speech.Snapshot.Status == SpeechModelDownloadStatus.Error)
        {
            // Hashing an existing Whisper file can take seconds on a busy disk.
            voiceCheck = Task.Run(() => !speech.EnsureStarted(userInitiated: true));
        }
    }

    public object Status(bool retry)
    {
        if (retry) Start();
        var checking = voiceCheck is not { IsCompletedSuccessfully: true };
        var snapshot = checking ? null : speech.Snapshot;
        var ready = !checking && (voiceCheck!.Result || snapshot!.Status == SpeechModelDownloadStatus.Done);
        var voiceFailed = voiceCheck?.IsFaulted == true || snapshot?.Status == SpeechModelDownloadStatus.Error;
        return new
        {
            enabled = true,
            voice = ready ? "done" : voiceFailed ? "error" : "running",
            downloaded = ready ? speech.Artifact.SizeBytes : snapshot?.DownloadedBytes ?? 0,
            total = speech.Artifact.SizeBytes,
            name = speech.Artifact.Name,
            message = voiceFailed ? snapshot?.Message : null,
            runtime = runtime is not { IsCompleted: true } ? "running" : models.RuntimeReady ? "done" : "error",
            runtimeDownloaded = models.RuntimeDownloaded,
            runtimeTotal = models.RuntimeTotal,
            runtimeMessage = models.RuntimeMessage
        };
    }
}
