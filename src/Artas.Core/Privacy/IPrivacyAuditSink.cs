namespace Artas.Core.Privacy;

public interface IPrivacyAuditSink
{
    void Record(TransmissionDecision decision);
}
