using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

internal sealed class WindowsPowerShellSpeechBackend : ISpeechSynthesisBackend
{
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
        $inputText = [Console]::In.ReadToEnd()
        Add-Type -AssemblyName System.Speech
        $synthesizer = New-Object System.Speech.Synthesis.SpeechSynthesizer
        $russianVoice = @($synthesizer.GetInstalledVoices() | Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.Name -like 'ru*' } | Select-Object -First 1)
        if ($russianVoice.Count -gt 0) { $synthesizer.SelectVoice($russianVoice[0].VoiceInfo.Name) }
        elseif ($inputText -match '[\u0400-\u04ff]') { throw 'Russian SAPI voice is missing' }
        $synthesizer.Rate = RATE_VALUE
        $synthesizer.Speak($inputText)
        $synthesizer.Dispose()
        """;

    private readonly string _powerShellPath;

    public WindowsPowerShellSpeechBackend()
        : this(DefaultPowerShellPath())
    {
    }

    internal WindowsPowerShellSpeechBackend(string powerShellPath) => _powerShellPath = powerShellPath;

    public string Name => "system-speech";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows System.Speech is unsupported on this operating system.";
            return false;
        }

        if (!File.Exists(_powerShellPath))
        {
            unavailableReason = "Windows PowerShell was not found, so the System.Speech backend cannot be used safely.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
    {
        if (!IsAvailable(out var reason))
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, reason ?? "Windows speech backend is unavailable.");
        }

        var arguments = new List<string> { "-NoProfile", "-NonInteractive", "-Command", Script.Replace("RATE_VALUE", Math.Clamp(rate, -10, 10).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) };
        try
        {
            await SpeechProcessRunner.RunAsync(_powerShellPath, arguments, text, cancellationToken).ConfigureAwait(false);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "Speech request completed by Windows System.Speech. Artas cannot independently prove audible playback.", Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was cancelled.", Name);
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, error.Message, Name);
        }
    }

    internal static string ScriptForRate(int rate) => Script.Replace("RATE_VALUE", Math.Clamp(rate, -10, 10).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string DefaultPowerShellPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
}
