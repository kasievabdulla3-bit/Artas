using System.Globalization;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetDateTimeToolAction : IToolAction
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("ru-RU");

    public ToolDefinition Definition { get; } = new("get_datetime", "Get local date or time.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        var kind = request.Intent.Arguments.TryGetValue("kind", out var value) && value is string text ? text : "datetime";
        var result = kind switch
        {
            "time" => now.ToString("HH:mm:ss", Culture),
            "date" => FormatDate(now),
            "tomorrow" => FormatDate(now.AddDays(1)),
            "yesterday" => FormatDate(now.AddDays(-1)),
            _ => now.ToString("dd MMMM yyyy, HH:mm:ss zzz", Culture),
        };
        return Task.FromResult(ToolExecutionResult.Success(result, result) with { OutputText = result });
    }

    private static string FormatDate(DateTimeOffset value) => value.ToString("dd MMMM yyyy, dddd", Culture);
}
