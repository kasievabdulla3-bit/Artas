using Artas.Core.Routing;
using Xunit;

namespace Artas.Core.Tests.Routing;

public sealed class CommandSuggestionCatalogTests
{
    [Fact]
    public void CatalogEntries_AreConcreteDeterministicCommands()
    {
        Assert.NotEmpty(CommandSuggestionCatalog.All);

        foreach (var suggestion in CommandSuggestionCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(suggestion.Command));
            Assert.False(string.IsNullOrWhiteSpace(suggestion.Description));
            Assert.False(string.IsNullOrWhiteSpace(suggestion.Category));
            Assert.DoesNotContain('<', suggestion.Command);
            Assert.NotNull(DeterministicRouter.Match(suggestion.Command));
        }
    }

    [Fact]
    public void CatalogEntries_AreUniqueAndDiscoveryFocused()
    {
        var commands = CommandSuggestionCatalog.All.Select(x => x.Command).ToArray();

        Assert.Equal(commands.Length, commands.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("который час", commands);
        Assert.Contains(commands, x => x.StartsWith("создай ", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(commands, x => x.StartsWith("найди ", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(commands, x => x.StartsWith("покажи окна", StringComparison.OrdinalIgnoreCase));
    }
}
