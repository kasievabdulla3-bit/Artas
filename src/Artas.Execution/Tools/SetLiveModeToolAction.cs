using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SetLiveModeToolAction(LiveControlModeState state) : IToolAction
{
    public ToolDefinition Definition { get; } = new("set_live_mode", "Enable or disable the session-local live screen-control mode for up to 10 minutes of active use.", ToolRiskLevel.LocalMutation, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (Seconds(request) is < 1 or > LiveControlModeState.MaxSeconds)
            return Task.FromResult(ToolValidationResult.Blocked("Укажите время от 1 секунды до 10 минут."));
        return Task.FromResult(request.Origin == ToolExecutionOrigin.AutonomousPlan
            ? ToolValidationResult.RequiresConfirmation("Изменить режим управления экраном?", "live-mode", $"set_live_mode|{ReadEnabled(request)}|{Seconds(request)}")
            : ToolValidationResult.Allowed("live-mode"));
    }

    private static int? Seconds(ToolExecutionRequest request) =>
        request.Intent.Arguments.TryGetValue("seconds", out var value) ? value as int? ?? 0 : null;

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var enabled = ReadEnabled(request);
        if (enabled)
        {
            state.Enable(Seconds(request));
        }
        else
        {
            state.Disable();
        }

        return Task.FromResult(ToolExecutionResult.Success(enabled
            ? Seconds(request) is { } seconds ? $"Live включён на {seconds} с." : "Live включён на 10 минут с последней команды управления экраном."
            : "Live режим выключен.", enabled
            ? "Нераспознанные команды управляют экраном, до 10 шагов за раз. Для выхода скажите «выключи Live режим»."
            : "Новые свободные инструкции больше не будут автоматически трактоваться как управление экраном."));
    }

    private static bool ReadEnabled(ToolExecutionRequest request) =>
        !request.Intent.Arguments.TryGetValue("enabled", out var raw) || raw is true or "true" or "True";
}
