using Artas.Core.Paths;

namespace Artas.Core.Customization;

public interface ICustomCommandService
{
    string StorePath { get; }

    Task<CustomCommandDocument> LoadEditableDocumentAsync(CancellationToken cancellationToken);

    Task<CustomCommandSaveResult> SaveRawTextAsync(string rawText, CancellationToken cancellationToken);

    CustomCommandDefinition? Match(string input);

    Task<CustomCommandExecutionResult> ExecuteAsync(CustomCommandDefinition command, string input, TrustedRoot? trustedRoot, CancellationToken cancellationToken);
}
