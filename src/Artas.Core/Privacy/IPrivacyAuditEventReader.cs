namespace Artas.Core.Privacy;

public interface IPrivacyAuditEventReader
{
    PrivacyAuditSnapshot ReadRecent(int limit);
}
