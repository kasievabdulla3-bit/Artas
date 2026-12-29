using System.Text.Json;
using Artas.Engine;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Execution.Tools;

namespace Artas.UI.Tests;

public sealed class DirectoryAccessTests
{
    [Fact]
    public async Task EditorChecksChatAttachmentAndOriginalBeforeSave()
    {
        var temp = Directory.CreateTempSubdirectory("artas-edit-");
        try
        {
            var path = Path.Combine(temp.FullName, "draft.md");
            await File.WriteAllTextAsync(path, "a\r\nb");
            var editor = new ChatAttachmentEditor();
            var first = await editor.ReadAsync("chat",path);
            await Assert.ThrowsAsync<InvalidOperationException>(() => editor.SaveAsync("other",[path],first.Id,"x"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => editor.SaveAsync("chat",[],first.Id,"x"));
            var time = File.GetLastWriteTimeUtc(path);
            await File.WriteAllTextAsync(path, "c\r\nd");
            File.SetLastWriteTimeUtc(path,time);
            await Assert.ThrowsAsync<ArtasException>(() => editor.SaveAsync("chat",[path],first.Id,"x"));
            Assert.Equal("c\r\nd",await File.ReadAllTextAsync(path));
            var second = await editor.ReadAsync("chat",path);
            await editor.SaveAsync("chat",[path],second.Id,"one\ntwo");
            Assert.Equal("one\r\ntwo", await File.ReadAllTextAsync(path));
            await Assert.ThrowsAsync<InvalidOperationException>(() => editor.SaveAsync("chat",[path],second.Id,"x"));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void RecentResultsKeepSeparateKindsAndChatScopes()
    {
        var recent = new Artas.Execution.LastCreatedArtifactState();
        recent.Remember("slides.pptx",false,"one");
        recent.Remember("notes.txt",false,"one");
        recent.Remember("folder",true,"one");
        recent.Remember("other.txt",false,"two");
        Assert.Equal("slides.pptx",recent.Find("one","открой последнюю презентацию")?.Path);
        Assert.Equal("notes.txt",recent.Find("one","открой последний файл")?.Path);
        Assert.Equal("folder",recent.Find("one")?.Path);
        Assert.Null(recent.Find("two","открой последнюю презентацию"));
        Assert.Null(recent.Current);
    }

    [Fact]
    public void OldProjectsNeedReviewAndNoParentIsGranted()
    {
        var test = Directory.CreateTempSubdirectory("artas-folders-");
        try
        {
            var a = test.CreateSubdirectory("a").FullName;
            var b = test.CreateSubdirectory("b").FullName;
            var c = test.CreateSubdirectory("c").FullName;
            var chats = Path.Combine(test.FullName,"desktop-chats");
            File.WriteAllText(Path.Combine(test.FullName,"desktop-directories.json"),JsonSerializer.Serialize(new[]{b}));
            var index = new DesktopDirectories(chats);
            Assert.Contains(index.List(), e => e.Path == b && e.Review && !e.Enabled);
            index.Set(a,true);
            index.Set(b,true);
            var reloaded = new DesktopDirectories(chats);
            var roots = reloaded.Snapshot();
            Assert.Contains(a,roots);
            Assert.Contains(b,roots);
            var run = TrustedRoot.Create(a).ForOperator([a,b]);
            var other = Path.Combine(c,"file.txt");
            Assert.Equal(Path.Combine(a,"file.txt"),UserFilePathResolver.Resolve(run,"file.txt"));
            Assert.Equal(Path.Combine(b,"file.txt"),UserFilePathResolver.Resolve(run,Path.Combine(b,"file.txt")));
            Assert.Throws<ArtasException>(() => UserFilePathResolver.Resolve(run,other));
            Assert.Equal(other,UserFilePathResolver.Resolve(run,other,allowAnySafeAbsolute:true));
            reloaded.Set(b,false);
            Assert.DoesNotContain(b,new DesktopDirectories(chats).Snapshot());
            File.WriteAllText(other,"Материал про кометы");
            Assert.Contains("кометы",ChatFileReader.Read([other],CancellationToken.None));
        }
        finally { test.Delete(true); }
    }
}
