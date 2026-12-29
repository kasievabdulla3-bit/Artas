using Artas.Core.Paths;

namespace Artas.Execution.Orchestration;

public interface IAutonomousStateVerifier
{
    Task<AutonomousStateVerificationResult> VerifyAsync(AutonomousStepVerification verification, TrustedRoot? trustedRoot, CancellationToken cancellationToken);
}
