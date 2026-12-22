using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView
{
    private enum Navigation { Open, Link, Back, Refresh, Automatic, Reattach }
    private sealed record PageRequest(LocalDocument Document, string Root, Navigation Mode,
        ReadingMark? Mark = null, string? Fragment = null);

    // The page being handed to the renderer. What the tab knows about its document is in docState.
    private PageRequest? pending;
    private CancellationTokenSource? updating;
    private bool opening, changedWhileOpening;

    internal void ForgetReading()
    {
        docState.ForgetReading();
        RefreshRecent();
    }

    private void Remember(ReadingMark? mark) => docState.Remember(mark);
    private void SaveReading() => docState.SaveReading();

    private async Task GoBackAsync()
    {
        if (opening || current is null || docState.LastVisit is not { } visit) return;
        if (docState.IsCurrent(visit.Path))
        {
            docState.DropLastVisit();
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
            if (mode == Navigation.Open) mark = SameFile(document) ? reading : docState.SavedMark(document.FullPath);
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

    private bool SameFile(LocalDocument document) => docState.IsCurrent(document.FullPath);

    // Only commit navigation once the renderer has a usable replacement for the visible page.
    private void Displayed(PageRequest page, Message message)
    {
        watchdog.Stop();
        var same = SameFile(page.Document);
        if (current is not null)
        {
            Remember(message.Previous);
            if (page.Mode == Navigation.Back) docState.DropLastVisit();
            else if (page.Mode == Navigation.Link || (!same && page.Mode == Navigation.Open)) docState.Push(reading);
            if (!same) SaveReading();
        }
        docState.Show(page.Document, page.Root);
        ResetImages();
        pending = null;
        opening = false;
        Tab.Header = page.Document.Filename;
        ToolTipService.SetToolTip(Tab, page.Document.FullPath);
        if (page.Mode is Navigation.Open or Navigation.Link or Navigation.Back) docState.ResumeHistory();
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
        if (!same || !docState.IsWatching || page.Mode == Navigation.Refresh) Watch();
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

    private void Watch()
    {
        try
        {
            docState.Watch(DispatcherQueue, () =>
            {
                if (!closing) ScheduleUpdate();
            });
            // Catch saves made between the first read and attaching the watcher.
            ScheduleUpdate();
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Warn("자동 갱신을 시작하지 못했습니다. F5로 다시 읽을 수 있습니다. " + e.Message);
        }
    }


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
