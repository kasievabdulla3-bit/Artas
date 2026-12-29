namespace Artas.Execution.Contracts;

public interface IShellCommandGuard
{
    CommandGuardReport Evaluate(ShellCommandRequest request);
}
