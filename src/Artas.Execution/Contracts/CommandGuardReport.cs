namespace Artas.Execution.Contracts;

public sealed record CommandGuardReport(
    CommandRisk Risk,
    CommandBlockReason BlockReason,
    string Explanation,
    IReadOnlyList<string> Evidence)
{
    public static CommandGuardReport Allowed(CommandRisk risk, string explanation, IReadOnlyList<string>? evidence = null) =>
        new(risk, CommandBlockReason.None, explanation, evidence ?? []);

    public static CommandGuardReport Blocked(CommandBlockReason reason, string explanation, IReadOnlyList<string>? evidence = null) =>
        new(CommandRisk.Blocked, reason, explanation, evidence ?? []);
}
