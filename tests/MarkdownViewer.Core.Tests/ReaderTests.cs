using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace MarkdownViewer.Core.Tests;

[TestClass]
public sealed class ReaderTests
{
    [TestMethod]
    public void SixDefaults()
    {
        var preferences = new Preferences();
        Assert.AreEqual(ReadingStyle.A, preferences.Style);
        Assert.AreEqual(ColorMode.System, preferences.Theme);
        Assert.AreEqual(new Typography(), preferences.Current);
        CollectionAssert.AreEqual(new[] { 800,760,660,920,940,730 },
            Enum.GetValues<ReadingStyle>().Select(s => Typography.Default(s).Width).ToArray());
        Assert.IsTrue(Typography.Default(ReadingStyle.F).Numbers);
        Assert.IsFalse(preferences.ShowToc);
    }

    [TestMethod]
    public void WidthFollowsStyleAndOutlineFollowsUser()
    {
        var path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".json");
        try
        {
            // Older releases wrote the preset's implicit outline flag with each customized style.
            File.WriteAllText(path, """{"style":"B","profiles":{"B":{"toc":true,"width":770,"size":19}}}""");
            var p = Preferences.Load(path);
            Assert.IsFalse(p.ShowToc);
            Assert.IsTrue(p.UseTabs);
            Assert.IsFalse(p.TocOnRight);
            Assert.AreEqual(770, p.Current.Width);
            Assert.AreEqual(19, p.Current.Size);
            Assert.IsTrue(p.LocalImages && p.WebImages);
            Assert.IsFalse(p.AutoLoadWeb);
            Assert.AreEqual(DiagramMode.Auto, p.Diagram);
            p.Diagram = DiagramMode.Orthogonal;
            p.LocalImages = false;
            p.WebImages = false;
            p.AutoLoadWeb = true;
            p.ShowToc = true;
            p.UseTabs = false;
            p.TocOnRight = true;
            p.Current = p.Current with { Width = 2000, FullWidth = true };
            p.Style = ReadingStyle.F;
            p.Current = p.Current with { Width = 320 };
            p.Save(path);
            var read = Preferences.Load(path);
            Assert.IsTrue(read.ShowToc);
            Assert.AreEqual(320, read.Current.Width);
            Assert.IsFalse(read.Current.FullWidth);
            read.Style = ReadingStyle.B;
            Assert.AreEqual(2000, read.Current.Width);
            Assert.IsTrue(read.Current.FullWidth);
            read.ResetCurrent();
            Assert.AreEqual(DiagramMode.Orthogonal, read.Diagram);
            Assert.IsFalse(read.LocalImages || read.WebImages);
            Assert.IsTrue(read.AutoLoadWeb);
            Assert.IsTrue(read.ShowToc);
            Assert.IsFalse(read.UseTabs);
            Assert.IsTrue(read.TocOnRight);
            Assert.IsFalse(read.Current.FullWidth);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void BackdropDefaultsAndRoundTrip()
    {
        var path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".json");
        try
        {
            // Settings written before the backdrop options keep the fixed Mica window and a solid body.
            File.WriteAllText(path, """{"style":"A"}""");
            var p = Preferences.Load(path);
            Assert.AreEqual(WindowBackdrop.Mica, p.Backdrop);
            Assert.IsFalse(p.BodyBackdrop);
            Assert.AreEqual(50, p.BodyOpacity);
            Assert.IsFalse(p.Translucent);
            p.Backdrop = WindowBackdrop.Acrylic;
            p.BodyBackdrop = true;
            p.BodyOpacity = 0;
            p.Save(path);
            var read = Preferences.Load(path);
            Assert.AreEqual(WindowBackdrop.Acrylic, read.Backdrop);
            Assert.AreEqual(0, read.BodyOpacity);
            Assert.IsTrue(read.Translucent);
            // Without a backdrop the body stays solid, but the choice is kept for later.
            read.Backdrop = WindowBackdrop.None;
            Assert.IsFalse(read.Translucent);
            Assert.IsTrue(read.BodyBackdrop);
            File.WriteAllText(path, """{"style":"A","backdrop":"micaAlt","bodyOpacity":140}""");
            read = Preferences.Load(path);
            Assert.AreEqual(WindowBackdrop.MicaAlt, read.Backdrop);
            Assert.AreEqual(50, read.BodyOpacity);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RoundTripAndIndependentReset()
    {
        var path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".json");
        try
        {
            var p = Preferences.Load(path);
            p.Current = p.Current with { Size=18, Wrap=true };
            p.Style = ReadingStyle.C;
            p.Current = p.Current with { Size=21, Mono="Consolas" };
            p.Theme = ColorMode.Dark;
            p.Save(path);
            var read = Preferences.Load(path);
            Assert.AreEqual(ReadingStyle.C, read.Style);
            Assert.AreEqual(21, read.Current.Size);
            Assert.AreEqual("Consolas", read.Current.Mono);
            read.ResetCurrent();
            Assert.AreEqual(19, read.Current.Size);
            read.Style = ReadingStyle.A;
            Assert.AreEqual(18, read.Current.Size);
            Assert.IsTrue(read.Current.Wrap);
            Assert.AreEqual(ColorMode.Dark, read.Theme);
            read.Save(path);
            Assert.AreEqual(18, Preferences.Load(path).Current.Size);
            File.WriteAllText(path, "{");
            Assert.AreEqual(new Typography(), Preferences.Load(path).Current);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public async Task UnicodeAndSpaces()
    {
        var file = Path.Combine(AppContext.BaseDirectory, $"테스트 문서 {Guid.NewGuid()}.MD");
        try
        {
            const string sample = "# 실제 문서\r\n    코드\n";
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                File.WriteAllText(file,sample,encoding);
                byte[] original = File.ReadAllBytes(file);
                var doc = await LocalDocument.OpenAsync(file);
                Assert.AreEqual(sample, doc.Markdown);
                CollectionAssert.AreEqual(original,File.ReadAllBytes(file));
            }
            File.WriteAllBytes(file,[0x80,0xc0]);
            await Assert.ThrowsAsync<InvalidDataException>(()=>LocalDocument.OpenAsync(file));
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public async Task RejectPrivateOrInsecureImagesBeforeConnecting()
    {
        foreach (var url in new[] { "http://example.com", "https://127.0.0.1/a", "https://[::1]/",
            "https://169.254.169.254/", "https://192.168.0.1/", "https://user@example.com/" })
            await Assert.ThrowsAsync<InvalidDataException>(() => WebImage.DownloadAsync(new Uri(url), default));
    }

    [TestMethod]
    public async Task ImageBoundaries()
    {
        var root = AppContext.BaseDirectory;
        var file = Path.Combine(root, Guid.NewGuid()+".md");
        var image = Path.Combine(root, Guid.NewGuid()+" 한글 도식(1)#.svg");
        try
        {
            File.WriteAllText(file, "ok");
            File.WriteAllText(image, "<svg/>");
            var doc = await LocalDocument.OpenAsync(file);
            var path = doc.ResolveImage("./"+Uri.EscapeDataString(Path.GetFileName(image)));
            Assert.AreEqual(image, path);
            Assert.AreEqual(new ImageData("image/svg+xml","<svg/>"), await LocalDocument.ReadImageAsync(path));
            await Assert.ThrowsAsync<InvalidDataException>(()=>LocalDocument.ReadImageAsync(file));
            Assert.AreEqual(image, doc.ResolveImage(image));
            Assert.AreEqual(image, doc.ResolveImage(new Uri(image).AbsoluteUri));
            Assert.AreEqual(image, doc.ResolveImage("../" + Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) + "/" + Path.GetFileName(image)));
            foreach (string target in new[] {
                "\\\\host\\path.png", "https://example.org/test.png", "image.svg:stream", "/absolute.svg" })
                Assert.Throws<InvalidDataException>(()=>doc.ResolveImage(target));
        }
        finally { File.Delete(file); File.Delete(image); }
    }
}
