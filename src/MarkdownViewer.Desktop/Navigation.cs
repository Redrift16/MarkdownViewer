using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView
{
    private enum Navigation { Open, Link, Back, Refresh, Automatic, Reattach }
    private sealed record Visit(string Path, string Root, ReadingMark Mark);
    private sealed record PageRequest(LocalDocument Document, string Root, Navigation Mode,
        ReadingMark? Mark = null, string? Fragment = null);

    private readonly ReadingHistory history = App.History;
    private readonly DispatcherTimer historyTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly List<Visit> back = [];
    private readonly Dictionary<string, string> chosenImages = [];
    private string root = "";
    private ReadingMark reading = new("start");
    private PageRequest? pending;
    private DocumentChanges? watcher;
    private CancellationTokenSource? updating;
    private bool opening, changedWhileOpening, historyDirty, historyCleared;

    private void ForgetReading()
    {
        historyTimer.Stop();
        historyDirty = false;
        historyCleared = true;
        RefreshRecent();
    }

    private void Remember(ReadingMark? mark)
    {
        if (current is null || mark is not { Valid: true }) return;
        reading = mark;
        if (historyCleared) return;
        historyDirty = true;
        historyTimer.Stop();
        historyTimer.Start();
    }

    private void SaveReading()
    {
        historyTimer.Stop();
        if (!historyDirty || current is null) return;
        try
        {
            history.Remember(current.FullPath, reading);
            historyDirty = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn("최근 문서와 읽던 위치를 저장할 수 없습니다. " + e.Message);
        }
    }

    private void Push(ReadingMark mark)
    {
        if (current is null || !mark.Valid) return;
        var visit = new Visit(current.FullPath, root, mark);
        if (back.LastOrDefault() == visit) return;
        if (back.Count == 100) back.RemoveAt(0);
        back.Add(visit);
    }

    private async Task GoBackAsync()
    {
        if (opening || current is null || back.Count == 0) return;
        var visit = back[^1];
        if (StringComparer.OrdinalIgnoreCase.Equals(current.FullPath, visit.Path))
        {
            back.RemoveAt(back.Count-1);
            if (FindBar.Visibility == Visibility.Visible) HideSearch();
            Send(new { kind = "restore", id = current.Id, mark = visit.Mark });
            Remember(visit.Mark);
            Browser.Focus(FocusState.Programmatic);
        }
        else await OpenAsync(visit.Path, Navigation.Back, visit.Root, visit.Mark);
    }

    private async Task FollowLinkAsync(string target)
    {
        if (current is null || opening) return;
        try
        {
            var link = current.ResolveLink(target, root);
            if (StringComparer.OrdinalIgnoreCase.Equals(current.FullPath, link.Path))
                await OpenLinkAsync(link.Path, root, link.Fragment);
            else Owner.OpenLink(link.Path, root, link.Fragment);
        }
        catch (InvalidDataException)
        {
            Warn("처음 연 폴더 안의 상대 경로 Markdown 링크만 따라갈 수 있습니다. 다른 문서는 파일 열기로 선택해 주세요.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Warn("연결된 문서를 열 수 없습니다. " + e.Message);
        }
    }

    internal Task OpenLinkAsync(string path, string scope, string? fragment)
        => OpenAsync(path, Navigation.Link, scope, fragment: fragment);

    internal Task OpenAsync(string path) => OpenAsync(path, Navigation.Open);

    private async Task OpenAsync(string path, Navigation mode,
        string? scope = null, ReadingMark? mark = null, string? fragment = null)
    {
        if (closing) return;
        int version = ++request;
        CancelUpdate();
        pending = null;
        opening = true;
        Warning.IsOpen = false;
        try
        {
            var document = await LocalDocument.OpenAsync(path);
            if (closing || request != version) return;
            if (mode == Navigation.Open) mark = SameFile(document) ? reading : history.Find(document.FullPath);
            pending = new(document, scope ?? document.Folder, mode, mark, fragment);
            if (ready) Display(pending);
        }
        catch (Exception ex)
        {
            if (closing || version != request) return;
            Failed(ex is DocumentTooLargeException ? ex.Message :
                "파일을 열 수 없습니다. 파일과 권한을 확인한 후 다시 열어 주세요. " + ex.Message);
        }
    }

    private bool SameFile(LocalDocument document) =>
        StringComparer.OrdinalIgnoreCase.Equals(current?.FullPath, document.FullPath);

    // Only commit navigation once the renderer has a usable replacement for the visible page.
    private void Displayed(PageRequest page, Message message)
    {
        watchdog.Stop();
        var same = SameFile(page.Document);
        if (current is not null)
        {
            Remember(message.Previous);
            if (page.Mode == Navigation.Back && back.Count > 0) back.RemoveAt(back.Count-1);
            else if (page.Mode == Navigation.Link || (!same && page.Mode == Navigation.Open)) Push(reading);
            if (!same) SaveReading();
        }
        if (!same) chosenImages.Clear();
        root = page.Root;
        ResetImages();
        current = page.Document;
        pending = null;
        opening = false;
        Tab.Header = current.Filename;
        ToolTipService.SetToolTip(Tab, current.FullPath);
        if (page.Mode is Navigation.Open or Navigation.Link or Navigation.Back) historyCleared = false;
        Welcome.Visibility = Visibility.Collapsed;
        Owner.UpdateTitle();
        TocButton.IsEnabled = message.Headings > 0;
        EditButton.IsEnabled = RefreshButton.IsEnabled = FindButton.IsEnabled = FocusButton.IsEnabled = true;
        Remember(message.Mark is { Valid:true } ? message.Mark : new("start"));
        if (!same) SaveReading();
        if (page.Mode is not (Navigation.Automatic or Navigation.Reattach)) HideSearch();
        else if (FindBar.Visibility == Visibility.Visible) Search(0, preservePosition:true);
        UpdateReader();
        Owner.Reveal();
        if (!same || watcher is null || page.Mode == Navigation.Refresh) Watch(current);
        else if (changedWhileOpening) ScheduleUpdate();
        changedWhileOpening = false;
    }

    private void Failed(string error)
    {
        watchdog.Stop();
        pending = null;
        opening = false;
        if (current is null)
        {
            Welcome.Visibility = Visibility.Visible;
            Tab.Header = "시작";
            RefreshRecent();
        }
        Warn(error);
        Owner.Reveal();
        if (changedWhileOpening)
        {
            changedWhileOpening = false;
            ScheduleUpdate();
        }
    }

    private void Watch(LocalDocument doc)
    {
        watcher?.Dispose();
        watcher = null;
        try
        {
            var queue = DispatcherQueue;
            int generation = ++watchGeneration;
            watcher = new DocumentChanges(doc, () => queue.TryEnqueue(() =>
            {
                if (!closing && generation == watchGeneration) ScheduleUpdate();
            }));
            // Catch saves made between the first read and attaching the watcher.
            ScheduleUpdate();
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Warn("자동 갱신을 시작하지 못했습니다. F5로 다시 읽을 수 있습니다. " + e.Message);
        }
    }

    private int watchGeneration;

    private void CancelUpdate()
    {
        updating?.Cancel();
        updating?.Dispose();
        updating = null;
    }

    private async void ScheduleUpdate()
    {
        if (current is null || closing) return;
        if (opening) { changedWhileOpening = true; return; }
        CancelUpdate();
        updating = new();
        var token = updating.Token;
        var previous = current;
        try
        {
            var document = await DocumentChanges.ReadStableAsync(previous, token);
            if (token.IsCancellationRequested || previous != current || closing) return;
            if (Warning.Message == UpdateFailure || Warning.Message.StartsWith("문서가 너무 큽니다.")) Warning.IsOpen = false;
            if (document.Markdown == previous.Markdown) return;
            opening = true;
            pending = new(document, root, Navigation.Automatic);
            if (ready) Display(pending);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!token.IsCancellationRequested && previous == current)
                Warn(ex is DocumentTooLargeException ? ex.Message + " 기존 화면을 유지합니다." : UpdateFailure);
        }
    }

    private const string UpdateFailure = "저장된 문서를 온전히 읽지 못해 기존 화면을 유지합니다. 파일을 다시 저장하거나 F5로 직접 새로 고쳐 주세요.";

    private Task RefreshAsync() => current is null || opening
        ? Task.CompletedTask : OpenAsync(current.FullPath, Navigation.Refresh, root);
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();
}
