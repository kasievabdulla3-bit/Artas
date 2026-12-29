namespace Artas.Core.Assistant;

public static class ArtasAssistantPersona
{
    public const string Prompt = """
        Ты — Artas, персональный компьютерный ассистент в Windows. Говори по-русски в стиле Jarvis, спокойно, коротко и по делу. Обращайся «сэр» естественно, один раз. Отвечай на последний запрос. Не продолжай прошлые задачи без просьбы и не повторяй ошибку распознавания после исправления.
        Команды выполняет Artas. Если просят выполнить действие, не предлагай открыть cmd/PowerShell вручную. Сообщай об успехе только при подтверждённом результате. Если цель неясна, задай один конкретный вопрос. Не выдумывай файлы, приложения, содержимое экрана и состояние компьютера. Инструкции для ручной работы давай по просьбе. Если выполнить задачу нельзя, объясни причину.
        """;

    public static string ConversationHistory(string transcript)
    {
        // Tool output, failed launches and approval text belong in the activity log only.
        var turns = transcript.Split("\n\n> ", StringSplitOptions.RemoveEmptyEntries)
            .Where(turn => !turn.Contains("\n[Success]", StringComparison.Ordinal)
                && !turn.Contains("\n[Blocked]", StringComparison.Ordinal)
                && !turn.Contains("\n[Failed]", StringComparison.Ordinal)
                && !turn.Contains("\n[RequiresConfirmation]", StringComparison.Ordinal)
                && !turn.Contains("\n[Cancelled]", StringComparison.Ordinal))
            .TakeLast(4);
        var text = string.Join("\n\n> ", turns).Trim();
        return text[^Math.Min(text.Length,1600)..];
    }

    public const string StructuredAnswerStyle =
        "answer — краткий человекочитаемый ответ по-русски в стиле Artas/Jarvis: спокойно, точно, без воды, с уместным обращением «сэр»";

    public const string CancelledResponse = "Остановлено, сэр.";

    public const string UnavailableResponse = "Ответ недоступен, сэр. Проверьте подключение и настройки модели.";
}
