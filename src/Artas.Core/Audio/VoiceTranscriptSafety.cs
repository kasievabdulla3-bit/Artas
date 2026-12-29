using System.Text;

namespace Artas.Core.Audio;

public static class VoiceTranscriptSafety
{
    public static bool IsClearlyUnusableTranscript(string text, out string? rejectionReason)
    {
        var normalized = (text ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            rejectionReason = "пустая расшифровка";
            return true;
        }

        if (ContainsBracketedNonSpeechEvent(normalized))
        {
            rejectionReason = "модель вернула метку постороннего звука, а не команду";
            return true;
        }

        if (!normalized.Any(char.IsLetterOrDigit))
        {
            rejectionReason = "расшифровка не содержит букв или цифр";
            return true;
        }

        if (IsKnownNonCommandMediaArtifact(normalized))
        {
            rejectionReason = "расшифровка выглядит как посторонняя медиа-вставка или титры, а не команда";
            return true;
        }

        if (HasClearRepetitionLoop(normalized))
        {
            rejectionReason = "расшифровка выглядит как повторяющийся артефакт распознавания и не будет выполнена";
            return true;
        }

        rejectionReason = null;
        return false;
    }

    private static bool ContainsBracketedNonSpeechEvent(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var close = text[index] switch
            {
                '[' => ']',
                '(' => ')',
                _ => '\0',
            };
            if (close == '\0')
            {
                continue;
            }

            var end = text.IndexOf(close, index + 1);
            if (end <= index + 1 || end - index > 80)
            {
                continue;
            }

            if (IsKnownNonSpeechEvent(text[(index + 1)..end]))
            {
                return true;
            }

            index = end;
        }

        return false;
    }

    private static bool IsKnownNonSpeechEvent(string content)
    {
        var normalized = content.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        if (normalized is "blankaudio" or "blank audio")
        {
            return true;
        }

        var tokens = Tokenize(normalized);
        if (tokens.Count == 2 && tokens[0] == "blank" && tokens[1] == "audio")
        {
            return true;
        }

        return tokens.Any(static token => token is
            "music" or "музыка" or
            "laughter" or "смех" or
            "applause" or "аплодисменты" or
            "silence" or "тишина" or
            "noise" or "шум" or
            "coughing" or "кашель" or
            "breathing" or "дыхание");
    }

    private static bool IsKnownNonCommandMediaArtifact(string text)
    {
        var tokens = Tokenize(text);
        if (tokens.Count == 0)
        {
            return false;
        }

        var normalized = string.Join(' ', tokens);
        if (normalized.StartsWith("редактор субтитров", StringComparison.Ordinal)
            || normalized.StartsWith("субтитры делал", StringComparison.Ordinal)
            || normalized.StartsWith("субтитры сделал", StringComparison.Ordinal)
            || normalized.StartsWith("subtitles by", StringComparison.Ordinal)
            || normalized.StartsWith("captions by", StringComparison.Ordinal)
            || normalized.StartsWith("спасибо за просмотр", StringComparison.Ordinal)
            || normalized.StartsWith("спасибо за внимание", StringComparison.Ordinal)
            || normalized.StartsWith("thank you for watching", StringComparison.Ordinal)
            || normalized.StartsWith("thanks for watching", StringComparison.Ordinal))
        {
            return true;
        }

        return tokens.Count <= 2 && tokens[^1] is "music" or "музыка";
    }

    private static bool HasClearRepetitionLoop(string text)
    {
        var tokens = Tokenize(text);
        if (tokens.Count >= 3 && tokens.Distinct(StringComparer.Ordinal).Count() == 1)
        {
            return true;
        }

        var consecutive = 1;
        for (var index = 1; index < tokens.Count; index++)
        {
            consecutive = string.Equals(tokens[index], tokens[index - 1], StringComparison.Ordinal) ? consecutive + 1 : 1;
            if (consecutive >= 4)
            {
                return true;
            }
        }

        foreach (var phraseLength in new[] { 2, 3 })
        {
            if (tokens.Count < phraseLength * 3)
            {
                continue;
            }

            for (var start = 0; start + phraseLength * 3 <= tokens.Count; start++)
            {
                var repeated = true;
                for (var repetition = 1; repetition < 3 && repeated; repetition++)
                {
                    for (var offset = 0; offset < phraseLength; offset++)
                    {
                        if (!string.Equals(tokens[start + offset], tokens[start + repetition * phraseLength + offset], StringComparison.Ordinal))
                        {
                            repeated = false;
                            break;
                        }
                    }
                }

                if (repeated)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(char.ToLowerInvariant(character));
                continue;
            }

            if (current.Length != 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length != 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
