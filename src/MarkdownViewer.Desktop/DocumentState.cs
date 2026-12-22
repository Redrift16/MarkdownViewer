using MarkdownViewer.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace MarkdownViewer.Desktop;

// What a tab knows about its document, apart from the view that shows it: the file, the folder its links
// may reach, the place being read and its entry in the recent list, the back stack, the images chosen for
// it and the watcher for saves. A tab carried to another window keeps this while its view replaces the
// WebView2. The page being handed to the renderer (pending, opening) stays with the view.
internal sealed class DocumentState
{
    internal sealed record Visit(string Path, string Root, ReadingMark Mark);

    private readonly ReadingHistory history;
    private readonly Action<string> warn;
    private readonly DispatcherTimer historyTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly List<Visit> back = [];
    private DocumentChanges? watcher;
    private int watchGeneration;
    private bool historyDirty, historyCleared;

    internal DocumentState(ReadingHistory history, Action<string> warn)
    {
        this.history = history;
        this.warn = warn;
        historyTimer.Tick += (_, _) => SaveReading();
    }

    internal LocalDocument? Current { get; private set; }
    internal string Root { get; private set; } = "";
    internal ReadingMark Reading { get; private set; } = new("start");
    internal Dictionary<string, string> ChosenImages { get; } = [];
    internal bool IsWatching => watcher is not null;
    internal Visit? LastVisit => back.Count > 0 ? back[^1] : null;

    internal bool IsCurrent(string path) => StringComparer.OrdinalIgnoreCase.Equals(Current?.FullPath, path);

    internal ReadingMark? SavedMark(string path) => history.Find(path);

    // Commit a page the renderer has displayed.
    internal void Show(LocalDocument document, string root)
    {
        if (!IsCurrent(document.FullPath)) ChosenImages.Clear();
        Root = root;
        Current = document;
    }

    internal void Remember(ReadingMark? mark)
    {
        if (Current is null || mark is not { Valid: true }) return;
        Reading = mark;
        if (historyCleared) return;
        historyDirty = true;
        historyTimer.Stop();
        historyTimer.Start();
    }

    internal void SaveReading()
    {
        historyTimer.Stop();
        if (!historyDirty || Current is null) return;
        try
        {
            history.Remember(Current.FullPath, Reading);
            historyDirty = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn("최근 문서와 읽던 위치를 저장할 수 없습니다. " + e.Message);
        }
    }

    // The recent list was cleared: stop recording this document until another page is opened.
    internal void ForgetReading()
    {
        historyTimer.Stop();
        historyDirty = false;
        historyCleared = true;
    }

    internal void ResumeHistory() => historyCleared = false;

    internal void Push(ReadingMark mark)
    {
        if (Current is null || !mark.Valid) return;
        var visit = new Visit(Current.FullPath, Root, mark);
        if (back.LastOrDefault() == visit) return;
        if (back.Count == 100) back.RemoveAt(0);
        back.Add(visit);
    }

    internal void DropLastVisit()
    {
        if (back.Count > 0) back.RemoveAt(back.Count - 1);
    }

    // Saves are reported on the queue; a watcher replaced in the meantime reports nothing.
    internal void Watch(DispatcherQueue queue, Action changed)
    {
        StopWatching();
        if (Current is null) return;
        int generation = ++watchGeneration;
        watcher = new DocumentChanges(Current, () => queue.TryEnqueue(() =>
        {
            if (generation == watchGeneration) changed();
        }));
    }

    internal void StopWatching()
    {
        watchGeneration++;
        watcher?.Dispose();
        watcher = null;
    }

    internal void Close()
    {
        StopWatching();
        SaveReading();
    }
}
