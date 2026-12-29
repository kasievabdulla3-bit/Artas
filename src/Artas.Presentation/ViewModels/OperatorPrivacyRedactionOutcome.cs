namespace Artas.Presentation.ViewModels;

public enum OperatorPrivacyRedactionOutcome
{
    Unknown,
    NoSecretsDetected,
    SecretsRedacted,
    SecretsDetectedNotRedacted,
    ScanIncomplete,
}
