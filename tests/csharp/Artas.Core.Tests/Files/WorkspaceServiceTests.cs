using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using System.Diagnostics;

namespace Artas.Core.Tests.Files;

public sealed class WorkspaceServiceTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-workspace-tests", Guid.NewGuid().ToString("N"));

    public WorkspaceServiceTests() => Directory.CreateDirectory(_rootPath);

    [Fact]
    public void Scan_returns_nested_project_files_and_hides_internal_state()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "src", "nested"));
        Directory.CreateDirectory(Path.Combine(_rootPath, ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(_rootPath, ".artas", "backups"));
        File.WriteAllText(Path.Combine(_rootPath, "README.md"), "hello");
        File.WriteAllText(Path.Combine(_rootPath, "src", "nested", "main.py"), "print('x')");
        File.WriteAllText(Path.Combine(_rootPath, ".git", "objects", "secret"), "internal");
        File.WriteAllText(Path.Combine(_rootPath, ".artas", "backups", "backup.bak"), "internal");
        var service = CreateService();

        var scan = service.Scan(Root(), CancellationToken.None);

        Assert.False(scan.ReadError);
        Assert.Contains(scan.Entries, entry => entry.RelativePath == "README.md" && !entry.IsDirectory);
        Assert.Contains(scan.Entries, entry => entry.RelativePath == "src/nested/main.py" && !entry.IsDirectory);
        Assert.DoesNotContain(scan.Entries, entry => entry.RelativePath.StartsWith(".git", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scan.Entries, entry => entry.RelativePath.StartsWith(".artas", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Open_marks_allowlisted_utf8_text_editable_and_binary_extension_read_only()
    {
        File.WriteAllText(Path.Combine(_rootPath, "notes.md"), "привет");
        File.WriteAllText(Path.Combine(_rootPath, "data.bin"), "plain utf8");
        var service = CreateService();

        var text = await service.OpenAsync(Root(), "notes.md", CancellationToken.None);
        var binaryExtension = await service.OpenAsync(Root(), "data.bin", CancellationToken.None);

        Assert.True(text.Editable);
        Assert.Equal("привет", text.Text);
        Assert.False(binaryExtension.Editable);
        Assert.Equal("формат нельзя безопасно редактировать как текст", binaryExtension.EditReason);
    }

    [Fact]
    public async Task Save_preserves_uniform_crlf_and_creates_local_backup()
    {
        var path = Path.Combine(_rootPath, "code.py");
        await File.WriteAllTextAsync(path, "one\r\ntwo\r\n");
        var service = CreateService();
        var opened = await service.OpenAsync(Root(), "code.py", CancellationToken.None);

        var saved = await service.SaveAsync(Root(), "code.py", "one\ntwo edited\n", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None);

        Assert.Equal("one\r\ntwo edited\r\n", await File.ReadAllTextAsync(path));
        Assert.Equal("one\r\ntwo edited\r\n", saved.Text);
        var backupDirectory = Path.Combine(_rootPath, ".artas", "backups");
        Assert.True(Directory.Exists(backupDirectory));
        Assert.Contains(Directory.GetFiles(backupDirectory, "*.bak"), file => File.ReadAllText(file) == "one\r\ntwo\r\n");
    }

    [Fact]
    public async Task Save_preserves_utf8_byte_order_mark()
    {
        var path = Path.Combine(_rootPath, "notes.md");
        await File.WriteAllBytesAsync(path, [0xEF, 0xBB, 0xBF, .."alpha"u8]);
        var service = CreateService();
        var opened = await service.OpenAsync(Root(), "notes.md", CancellationToken.None);

        Assert.Equal("\ufeffalpha", opened.Text);
        var saved = await service.SaveAsync(Root(), "notes.md", opened.Text + " edited", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None);

        var raw = await File.ReadAllBytesAsync(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], raw.Take(3).ToArray());
        Assert.Equal("\ufeffalpha edited", saved.Text);
    }

    [Fact]
    public async Task Save_rejects_external_modification_without_overwriting_it()
    {
        var path = Path.Combine(_rootPath, "notes.md");
        File.WriteAllText(path, "original");
        var service = CreateService();
        var opened = await service.OpenAsync(Root(), "notes.md", CancellationToken.None);
        await Task.Delay(20);
        File.WriteAllText(path, "external and longer");

        var ex = await Assert.ThrowsAsync<ArtasException>(() => service.SaveAsync(Root(), "notes.md", "editor", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None));

        Assert.Equal(ArtasErrorCode.FileConflict, ex.Code);
        Assert.Equal("external and longer", File.ReadAllText(path));
    }

    [Fact]
    public async Task Save_rejects_same_size_same_timestamp_content_substitution()
    {
        var path = Path.Combine(_rootPath, "notes.md");
        File.WriteAllText(path, "alpha");
        var service = CreateService();
        var opened = await service.OpenAsync(Root(), "notes.md", CancellationToken.None);
        File.WriteAllText(path, "bravo");
        File.SetLastWriteTimeUtc(path, opened.LastWriteTimeUtc.UtcDateTime);

        var ex = await Assert.ThrowsAsync<ArtasException>(() => service.SaveAsync(Root(), "notes.md", "editor", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None));

        Assert.Equal(ArtasErrorCode.FileConflict, ex.Code);
        Assert.Equal("bravo", File.ReadAllText(path));
    }

    [Fact]
    public async Task Save_rejects_unsupported_format_before_creating_backup()
    {
        var path = Path.Combine(_rootPath, "data.bin");
        File.WriteAllText(path, "plain utf8");
        var service = CreateService();
        var opened = await service.OpenAsync(Root(), "data.bin", CancellationToken.None);

        await Assert.ThrowsAsync<ArtasException>(() => service.SaveAsync(Root(), "data.bin", "changed", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None));

        Assert.Equal("plain utf8", File.ReadAllText(path));
        Assert.False(Directory.Exists(Path.Combine(_rootPath, ".artas")));
    }

    [Fact]
    public async Task Open_marks_hard_link_aliases_read_only_and_save_rejects_them()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Path.Combine(_rootPath, "notes.md");
        var alias = Path.Combine(_rootPath, "alias.md");
        File.WriteAllText(path, "alpha");
        var start = new ProcessStartInfo("/usr/bin/ln") { RedirectStandardError = true };
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(alias);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var service = CreateService();

        var opened = await service.OpenAsync(Root(), "notes.md", CancellationToken.None);

        Assert.Equal("alpha", opened.Text);
        Assert.False(opened.Editable);
        Assert.Contains("hard-link", opened.EditReason);
        var ex = await Assert.ThrowsAsync<ArtasException>(() => service.SaveAsync(Root(), "notes.md", "changed", opened.Length, opened.LastWriteTimeUtc, opened.ContentFingerprint, CancellationToken.None));
        Assert.Contains("hard-link", ex.Message);
        Assert.Equal("alpha", File.ReadAllText(path));
    }

    [Fact]
    public async Task Internal_git_and_backup_paths_are_not_opened_even_directly()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, ".git"));
        Directory.CreateDirectory(Path.Combine(_rootPath, ".artas"));
        Directory.CreateDirectory(Path.Combine(_rootPath, "nested", ".git"));
        File.WriteAllText(Path.Combine(_rootPath, ".git", "config"), "internal");
        File.WriteAllText(Path.Combine(_rootPath, ".artas", "backups.json"), "internal");
        File.WriteAllText(Path.Combine(_rootPath, "nested", ".git", "config"), "nested internal");
        var service = CreateService();

        await Assert.ThrowsAsync<ArtasException>(() => service.OpenAsync(Root(), ".git/config", CancellationToken.None));
        await Assert.ThrowsAsync<ArtasException>(() => service.OpenAsync(Root(), ".artas/backups.json", CancellationToken.None));
        await Assert.ThrowsAsync<ArtasException>(() => service.OpenAsync(Root(), "nested/.git/config", CancellationToken.None));
    }

    private static WorkspaceService CreateService() => new(new SafeTextFileStore());

    private TrustedRoot Root() => TrustedRoot.Create(_rootPath);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootPath))
            {
                Directory.Delete(_rootPath, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
