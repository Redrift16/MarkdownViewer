using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MarkdownViewer.Core.Tests;

[TestClass]
public sealed class DailyUseTests
{
    private readonly string folder = Path.Combine(AppContext.BaseDirectory, "읽기 " + Guid.NewGuid().ToString("N"));
    private string MainFile => Path.Combine(folder, "문서 1.md");

    [TestInitialize]
    public void SetUp()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(MainFile, "# 첫 본문\n\n원래 문장");
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(folder, true);

    [TestMethod]
    public async Task LinkAndFragmentRespectSelectedFolder()
    {
        string sub = Directory.CreateDirectory(Path.Combine(folder, "경로")).FullName;
        string linked = Path.Combine(sub, "예제 문서.MD");
        File.WriteAllText(linked, "## 다음");
        var doc = await LocalDocument.OpenAsync(MainFile);
        var link = doc.ResolveLink("경로/예제%20문서.MD#%EB%8B%A4%EC%9D%8C", folder);
        Assert.AreEqual((linked,"다음"),link);
        var other = await LocalDocument.OpenAsync(link.Path);
        Assert.AreEqual(MainFile, other.ResolveLink("../문서%201.md",folder).Path);
        foreach (var target in new[] { "../../test.md", "..%2f%2e%2e%2foutside.md", "file:///C:/secret.md",
            "https://example.org/page.md", @"\\server\docs\test.md", "/absolute.md", "문서.md:other.md" })
            Assert.Throws<InvalidDataException>(()=>other.ResolveLink(target,folder));
        Assert.Throws<FileNotFoundException>(()=>doc.ResolveLink("사라짐.md", folder));
        File.WriteAllText(Path.Combine(sub, "other.bat"), "text");
        Assert.Throws<InvalidDataException>(()=>other.ResolveLink("other.bat", folder));
    }

    [TestMethod]
    public void RecentFilesDeduplicateBoundAndRecover()
    {
        var path = Path.Combine(folder,"reading.json");
        var log = new ReadingHistory(path);
        Assert.IsEmpty(log.Read());
        for (int i=0; i<=ReadingHistory.Capacity; i++)
            log.Remember(Path.Combine(folder,i+".md"),new("start"));
        var latest = new ReadingMark("block", 123, 456, 12, 4, 789, -6, .6);
        log.Remember(Path.Combine(folder,"2.MD"), latest);
        var otherInstance = new ReadingHistory(path);
        Assert.AreEqual(ReadingHistory.Capacity, otherInstance.Read().Count);
        Assert.AreEqual(latest, otherInstance.Find(Path.Combine(folder,"2.md")));
        Assert.IsNull(otherInstance.Find(Path.Combine(folder,"0.md")));
        otherInstance.Remember(MainFile,new("end"));
        Assert.AreEqual(MainFile, log.Read().First().Path);
        log.Remember(MainFile,new("block",Ratio:2));
        Assert.AreEqual("end",log.Find(MainFile)?.Edge);
        File.WriteAllText(path,"{");
        Assert.IsEmpty(log.Read());
        log.Remember(MainFile,latest);
        Assert.AreEqual(latest,log.Find(MainFile));
    }

    [TestMethod]
    public void ClearForgetsPathsAndPositionsOnly()
    {
        var path = Path.Combine(folder,"reading.json");
        var history = new ReadingHistory(path);
        var other = new ReadingHistory(path);
        history.Remember(MainFile, new("end"));
        history.Remember(Path.Combine(folder,"missing.md"), new("start"));
        other.Clear();
        Assert.IsEmpty(history.Read());
        Assert.IsNull(history.Find(MainFile));
        Assert.AreEqual("# 첫 본문\n\n원래 문장", File.ReadAllText(MainFile));
        history.Clear();
        other.Remember(MainFile, new("start"));
        Assert.AreEqual("start", history.Find(MainFile)?.Edge);
    }

    [TestMethod]
    public async Task OpenReadOnlyFileAndPassOneEditorArgument()
    {
        var path = Path.Combine(folder,"예제 & 파일 (두 번째).md");
        File.Move(MainFile,path);
        File.SetAttributes(path,FileAttributes.ReadOnly);
        try
        {
            var doc = await LocalDocument.OpenAsync(path);
            foreach (var exe in new[] { "Code.exe","Zettlr.exe" })
            {
                var start = Editors.StartInfo(exe,doc);
                Assert.AreEqual(exe,start.FileName);
                Assert.AreEqual(path,start.ArgumentList.Single());
                Assert.IsFalse(start.UseShellExecute);
            }
            Assert.AreEqual(doc.Markdown,File.ReadAllText(path));
        }
        finally { File.SetAttributes(path,FileAttributes.Normal); }
    }

    [TestMethod]
    public async Task ReplacementAndLockDoNotLoseUpdates()
    {
        var doc = await LocalDocument.OpenAsync(MainFile);
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new DocumentChanges(doc,()=>seen.TrySetResult());
        var replacement = Path.Combine(folder,"새 버전.tmp");
        File.WriteAllText(replacement, "교체한 내용");
        File.Move(replacement,MainFile,true);
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        Task<LocalDocument> read;
        using (File.Open(MainFile, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            read = DocumentChanges.ReadStableAsync(doc,timeout.Token);
            await Task.Delay(500);
            Assert.IsFalse(read.IsCompleted);
        }
        Assert.AreEqual("교체한 내용",(await read).Markdown);
        Assert.AreEqual("# 첫 본문\n\n원래 문장",doc.Markdown);
    }

    [TestMethod]
    public async Task EmptyAndMissingSavesProtectPreviousDocument()
    {
        var doc = await LocalDocument.OpenAsync(MainFile);
        File.WriteAllText(MainFile,"");
        await Assert.ThrowsAsync<InvalidDataException>(()=>DocumentChanges.ReadStableAsync(doc,CancellationToken.None));
        File.Move(MainFile,MainFile+".bak");
        await Assert.ThrowsAsync<FileNotFoundException>(()=>DocumentChanges.ReadStableAsync(doc,CancellationToken.None));
        using var stop = new CancellationTokenSource();
        var obsolete = DocumentChanges.ReadStableAsync(doc,stop.Token);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(()=>obsolete);
        Assert.AreEqual("# 첫 본문\n\n원래 문장",doc.Markdown);
    }

    [TestMethod]
    public async Task DocumentSizeLimitIsCheckedBeforeDisplay()
    {
        await File.WriteAllTextAsync(MainFile, new string('a', LocalDocument.MaximumBytes));
        Assert.AreEqual(LocalDocument.MaximumBytes, (await LocalDocument.OpenAsync(MainFile)).Markdown.Length);
        var doc = await LocalDocument.OpenAsync(MainFile);
        await File.AppendAllTextAsync(MainFile, "b");
        var error = await Assert.ThrowsAsync<DocumentTooLargeException>(()=>LocalDocument.OpenAsync(MainFile));
        Assert.IsInstanceOfType<IOException>(error);
        // An automatic update gives up at once and keeps the page that is already displayed.
        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<DocumentTooLargeException>(()=>DocumentChanges.ReadStableAsync(doc, CancellationToken.None));
        Assert.IsLessThan(TimeSpan.FromSeconds(1.5), DateTime.UtcNow - started);
        Assert.AreEqual(LocalDocument.MaximumBytes, doc.Markdown.Length);
    }

    [TestMethod]
    public void LaunchFilesResolveAgainstTheCallersFolder()
    {
        string sub = Directory.CreateDirectory(Path.Combine(folder, "하위 폴더")).FullName;
        var files = LaunchFiles.From(["MarkdownViewer.exe", @".\문서 1.md", @"하위 폴더\..\문서 1.MD", "메모.txt",
            Path.Combine(sub, "둘.markdown"), "C:상대.md"], folder);
        CollectionAssert.AreEqual(new[] { MainFile, Path.Combine(sub, "둘.markdown") }, files.Paths.ToArray());
        StringAssert.Contains(files.Warning, "1개");
        var unknown = LaunchFiles.From([@".\문서 1.md", Path.Combine(sub, "둘.mkd")], null);
        CollectionAssert.AreEqual(new[] { Path.Combine(sub, "둘.mkd") }, unknown.Paths.ToArray());
        Assert.IsNotNull(unknown.Warning);
        var many = LaunchFiles.From(Enumerable.Range(0, LaunchFiles.Limit + 3).Select(i => $"{i}.md"), folder);
        Assert.HasCount(LaunchFiles.Limit, many.Paths);
        StringAssert.Contains(many.Warning, "3개");
    }

    [TestMethod]
    public void RedirectedLaunchFindsTheWorkingFolderOnce()
    {
        const string line = "MarkdownViewer.exe \".\\문서 1.md\"";
        LaunchFiles.SaveWorkingFolder(folder, line, @"D:\작업 폴더");
        Assert.IsNull(LaunchFiles.TakeWorkingFolder(folder, line + " "));
        Assert.AreEqual(@"D:\작업 폴더", LaunchFiles.TakeWorkingFolder(folder, line));
        Assert.IsNull(LaunchFiles.TakeWorkingFolder(folder, line));
    }

    [TestMethod]
    public async Task ImagesBelowAJunctionShowButRedirectionsBelowTheDocumentDoNot()
    {
        string real = Directory.CreateDirectory(Path.Combine(folder, "실제")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(folder, "바깥")).FullName;
        File.WriteAllText(Path.Combine(real, "문서.md"), "![](그림.svg)");
        File.WriteAllText(Path.Combine(real, "그림.svg"), "<svg/>");
        File.WriteAllText(Path.Combine(outside, "숨김.svg"), "<svg/>");
        string linked = Path.Combine(folder, "연결");
        string bypass = Path.Combine(real, "우회");
        Junction(linked, real);
        Junction(bypass, outside);
        try { await CheckJunctionImagesAsync(linked); }
        finally
        {
            Directory.Delete(bypass);
            Directory.Delete(linked);
        }
    }

    private static async Task CheckJunctionImagesAsync(string linked)
    {
        var doc = await LocalDocument.OpenAsync(Path.Combine(linked, "문서.md"));
        var image = doc.ResolveImage("그림.svg");
        Assert.AreEqual(new ImageData("image/svg+xml", "<svg/>"), await LocalDocument.ReadImageAsync(image, doc.Folder));
        await Assert.ThrowsAsync<InvalidDataException>(()=>LocalDocument.ReadImageAsync(image));
        Assert.Throws<InvalidDataException>(()=>doc.ResolveImage("우회/숨김.svg"));
        Assert.Throws<InvalidDataException>(()=>doc.ResolveImage(Path.Combine(linked, "..", "연결", "우회", "숨김.svg")));
        Assert.Throws<InvalidDataException>(()=>doc.ResolveLink("우회/다른.md", doc.Folder));
    }

    private static void Junction(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", link, target }, CreateNoWindow = true,
            RedirectStandardOutput = true, UseShellExecute = false
        })!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);
    }
}
