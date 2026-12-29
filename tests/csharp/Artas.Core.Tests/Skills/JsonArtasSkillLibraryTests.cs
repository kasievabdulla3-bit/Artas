using Artas.Core.Errors;
using Artas.Infrastructure.Skills;
using Xunit;

namespace Artas.Core.Tests.Skills;

public sealed class JsonArtasSkillLibraryTests
{
    [Fact]
    public async Task ImportPersistReopenEnableDisableAndRemoveSkill()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skills-");
        try
        {
            var path = Path.Combine(directory.FullName, "skills.json");
            string id;
            using (var library = new JsonArtasSkillLibrary(path))
            {
                var imported = await library.ImportAsync("Review style", "# Rules\nAnswer concisely.", TestContext.Current.CancellationToken);
                Assert.True(imported.Success, imported.Message);
                Assert.NotNull(imported.Profile);
                Assert.True(imported.Profile.Enabled);
                id = imported.Profile.Id;
            }

            Assert.True(File.Exists(path));
            if (OperatingSystem.IsLinux())
            {
                var mode = File.GetUnixFileMode(path);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
            }

            using (var reopened = new JsonArtasSkillLibrary(path))
            {
                var stored = Assert.Single(await reopened.ListAsync(TestContext.Current.CancellationToken));
                Assert.Equal(id, stored.Id);
                Assert.Equal("Review style", stored.Name);

                var disabled = await reopened.SetEnabledAsync(id, false, TestContext.Current.CancellationToken);
                Assert.True(disabled.Success, disabled.Message);
                Assert.False(disabled.Profile!.Enabled);
            }

            using (var reopened = new JsonArtasSkillLibrary(path))
            {
                Assert.False(Assert.Single(await reopened.ListAsync(TestContext.Current.CancellationToken)).Enabled);
                var removed = await reopened.RemoveAsync(id, TestContext.Current.CancellationToken);
                Assert.True(removed.Success, removed.Message);
                Assert.Empty(await reopened.ListAsync(TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task ValidationRejectsDuplicatesControlTextAndEnabledBudgetOverflow()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skills-");
        try
        {
            using var library = new JsonArtasSkillLibrary(Path.Combine(directory.FullName, "skills.json"));
            var large = new string('a', JsonArtasSkillLibrary.MaxSkillChars);
            Assert.True((await library.ImportAsync("one", large, TestContext.Current.CancellationToken)).Success);
            Assert.True((await library.ImportAsync("two", large, TestContext.Current.CancellationToken)).Success);

            var overflow = await library.ImportAsync("three", "x", TestContext.Current.CancellationToken);
            Assert.False(overflow.Success);
            Assert.Contains("prompt budget", overflow.Message, StringComparison.Ordinal);

            var duplicate = await library.ImportAsync("ONE", "short", TestContext.Current.CancellationToken);
            Assert.False(duplicate.Success);
            Assert.Contains("already exists", duplicate.Message, StringComparison.Ordinal);

            var control = await library.ImportAsync("bad", "bad\0content", TestContext.Current.CancellationToken);
            Assert.False(control.Success);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task UpdateRenamesContentAndRejectsDuplicateNamesWithoutDisablingSkill()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skills-");
        try
        {
            using var library = new JsonArtasSkillLibrary(Path.Combine(directory.FullName, "skills.json"));
            var first = await library.ImportAsync("first", "one", TestContext.Current.CancellationToken);
            var second = await library.ImportAsync("second", "two", TestContext.Current.CancellationToken);
            Assert.True(first.Success && second.Success);

            var duplicate = await library.UpdateAsync(first.Profile!.Id, "SECOND", "changed", TestContext.Current.CancellationToken);
            Assert.False(duplicate.Success);

            var updated = await library.UpdateAsync(first.Profile!.Id, "renamed", "changed content", TestContext.Current.CancellationToken);
            Assert.True(updated.Success, updated.Message);
            Assert.True(updated.Profile!.Enabled);
            Assert.Equal("changed content", updated.Profile.Content);

            var stored = await library.ListAsync(TestContext.Current.CancellationToken);
            Assert.Contains(stored, skill => skill.Id == first.Profile.Id && skill.Name == "renamed" && skill.Content == "changed content" && skill.Enabled);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task CorruptOrSharedReadableStoreFailsClosed()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skills-");
        try
        {
            var path = Path.Combine(directory.FullName, "skills.json");
            await File.WriteAllTextAsync(path, "not json", TestContext.Current.CancellationToken);
            using var library = new JsonArtasSkillLibrary(path);
            await Assert.ThrowsAsync<ArtasException>(() => library.ListAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
