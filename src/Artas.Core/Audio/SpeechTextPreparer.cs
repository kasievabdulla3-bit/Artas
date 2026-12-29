using Artas.Core.Privacy;

namespace Artas.Core.Audio;

public static class SpeechTextPreparer
{
    public const int MaxSpeechChars = 500;
    public const string SecretReplacement = "Ответ содержит возможные секреты, поэтому я не буду озвучивать его.";

    public static SpeechTextPreparation Prepare(string? text)
    {
        var normalized = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var clean = string.Concat(normalized.Where(character => !char.IsControl(character)));
        if (clean.Length > MaxSpeechChars)
        {
            clean = clean[..MaxSpeechChars].TrimEnd();
            if (clean.Length != 0 && char.IsHighSurrogate(clean[^1]))
            {
                clean = clean[..^1];
            }
        }

        if (clean.Length == 0)
        {
            return new SpeechTextPreparation(string.Empty, false, true);
        }

        if (PrivacyGateway.Scan(clean).Count != 0)
        {
            return new SpeechTextPreparation(SecretReplacement, true, false);
        }

        return new SpeechTextPreparation(clean, false, false);
    }
}
