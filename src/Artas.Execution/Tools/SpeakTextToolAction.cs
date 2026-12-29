using System.Security.Cryptography;
using System.Text;
using Artas.Core.Audio;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SpeakTextToolAction(ITextToSpeechService speechService) : IToolAction
{
    public ToolDefinition Definition { get; } = new("speak_text", "Speak bounded privacy-filtered text through an available local OS speech backend.", ToolRiskLevel.ExternalEffect, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadArguments(request, out var text, out var rate, out var error))
        {
            return Task.FromResult(ToolValidationResult.Blocked(error!));
        }

        var effectiveRate = rate ?? speechService.DefaultRate;
        var capability = speechService.GetCapability();
        if (!capability.Enabled)
        {
            return Task.FromResult(ToolValidationResult.Blocked("Speech output is disabled in Artas settings."));
        }

        if (!capability.Available)
        {
            return Task.FromResult(ToolValidationResult.Blocked("Local speech synthesis is unavailable: " + (capability.UnavailableReason ?? "no supported backend")));
        }

        var preparation = SpeechTextPreparer.Prepare(text);
        if (preparation.Empty)
        {
            return Task.FromResult(ToolValidationResult.Blocked("There is no speakable text after whitespace normalization."));
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            return Task.FromResult(ToolValidationResult.RequiresConfirmation(
                "Автономный план хочет озвучить текст через локальный системный speech backend. Подтверждение привязано к точному privacy-filtered тексту и скорости; секрето-подобный текст заменяется безопасным предупреждением.",
                ExactTarget(preparation, effectiveRate),
                Fingerprint(preparation.Text, effectiveRate)));
        }

        return Task.FromResult(ToolValidationResult.Allowed(ExactTarget(preparation, effectiveRate)));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadArguments(request, out var text, out var rate, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        var effectiveRate = rate ?? speechService.DefaultRate;
        var preparation = SpeechTextPreparer.Prepare(text);
        if (preparation.Empty)
        {
            return ToolExecutionResult.Blocked("There is no speakable text after whitespace normalization.");
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            var fingerprint = Fingerprint(preparation.Text, effectiveRate);
            if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return ToolExecutionResult.ConfirmationRequired(
                    "Автономный план хочет озвучить текст через локальный системный speech backend. Подтверждение привязано к точному privacy-filtered тексту и скорости.",
                    ExactTarget(preparation, effectiveRate),
                    fingerprint);
            }
        }

        var result = await speechService.SpeakAsync(text!, rate, cancellationToken).ConfigureAwait(false);
        var safety = result.SafetySubstituted ? " Secret-shaped source text was not spoken; a safe warning was substituted." : string.Empty;
        return result.Status switch
        {
            SpeechSynthesisStatus.Spoken => ToolExecutionResult.Success("Speech synthesis request completed." + safety, result.Message + " Backend: " + (result.Backend ?? "unknown") + "."),
            SpeechSynthesisStatus.Cancelled => ToolExecutionResult.Cancelled(),
            SpeechSynthesisStatus.Unavailable => ToolExecutionResult.Blocked("Local speech synthesis is unavailable.", result.Message),
            SpeechSynthesisStatus.Blocked or SpeechSynthesisStatus.Skipped => ToolExecutionResult.Blocked(result.Message + safety),
            _ => ToolExecutionResult.Failed("Speech synthesis failed.", result.Message),
        };
    }

    private static string ExactTarget(SpeechTextPreparation preparation, int rate) =>
        (preparation.SafetySubstituted ? "secret-shaped source redacted; safe warning" : "privacy-filtered text") + ", rate " + rate.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": «" + ExternalTextSanitizer.SanitizeSingleLine(preparation.Text, SpeechTextPreparer.MaxSpeechChars) + "»";

    private static string Fingerprint(string speechText, int rate) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("speak_text|" + speechText.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + speechText + "|" + rate.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToLowerInvariant();

    private static bool TryReadArguments(ToolExecutionRequest request, out string? text, out int? rate, out string? error)
    {
        text = null;
        rate = null;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("text", out var rawText) || rawText is null)
        {
            error = "speak_text requires a text argument.";
            return false;
        }

        text = rawText.ToString() ?? string.Empty;
        if (text.Length is 0 or > SpeechTextPreparer.MaxSpeechChars)
        {
            error = "Speech text must contain 1-" + SpeechTextPreparer.MaxSpeechChars + " characters before normalization.";
            return false;
        }

        if (request.Intent.Arguments.TryGetValue("rate", out var rawRate) && rawRate is not null)
        {
            int parsedRate;
            if (rawRate is int intRate)
            {
                parsedRate = intRate;
            }
            else if (rawRate is long longRate && longRate is >= int.MinValue and <= int.MaxValue)
            {
                parsedRate = (int)longRate;
            }
            else if (!int.TryParse(rawRate.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsedRate))
            {
                error = "Speech rate must be an integer.";
                return false;
            }

            rate = parsedRate;
            if (rate is < -10 or > 10)
            {
                error = "Speech rate must be between -10 and 10.";
                return false;
            }
        }

        return true;
    }
}
