namespace Artas.Core.Models;

public sealed record LocalModelInventorySnapshot(IReadOnlyList<LocalModelInfo> Models, LocalModelInfo? SelectedModel);
