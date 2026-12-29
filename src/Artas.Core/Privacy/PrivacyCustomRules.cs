namespace Artas.Core.Privacy;

public sealed record PrivacyCustomRules(
    bool AllowCloud,
    bool BlockOnSecrets,
    bool RedactSecrets,
    bool AllowFileContext,
    bool AllowMemoryContext);
