using System.Text.Json;
using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.System;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView
{
    private const string Host = "reader.markdownviewer.invalid";
    private const string ReaderUrl = "https://" + Host + "/index.html";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task InitializeReaderAsync(Microsoft.UI.Xaml.Controls.WebView2 browser)
    {
        string assets = Path.Combine(AppContext.BaseDirectory, "Reader");
        if (!File.Exists(Path.Combine(assets, "index.html"))) throw new FileNotFoundException("Reader/index.html");
        Directory.CreateDirectory(App.DataFolder);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(App.DataFolder, "WebView2"),
            EnvironmentVariableTarget.Process);
        await browser.EnsureCoreWebView2Async();
        if (closing || browser != Browser) return;
        var web = browser.CoreWebView2;
        ApplyMemoryTarget();
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.AreDefaultScriptDialogsEnabled = false;
        web.Settings.IsStatusBarEnabled = false;
        web.Settings.AreBrowserAcceleratorKeysEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
        web.NavigationStarting += (_, args) =>
        {
            args.Cancel = args.Uri != ReaderUrl;
            if (!args.Cancel) ready = false;
        };
        web.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess && !closing && browser == Browser) Failed("읽기 화면 로드 실패 · " + args.WebErrorStatus);
        };
        web.NewWindowRequested += async (_, args) =>
        {
            args.Handled = true;
            if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out var url) &&
                url.Scheme is "https" or "http" && url.Host != Host)
            {
                try { if (!await Launcher.LaunchUriAsync(url)) Warn("웹 링크를 열 수 없습니다."); }
                catch (Exception) { Warn("웹 링크를 열 수 없습니다."); }
            }
        };
        web.DownloadStarting += (_, args) => args.Cancel = true;
        web.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        web.ProcessFailed += (_, args) =>
        {
            if (browser != Browser || closing) return;
            // A renderer or browser process that ended takes only this page with it. Other kinds recover by themselves.
            if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or CoreWebView2ProcessFailedKind.BrowserProcessExited)
                DispatcherQueue.TryEnqueue(() => RestartReader("읽기 화면이 예기치 않게 종료되어 다시 표시했습니다."));
        };
        web.WebMessageReceived += (sender, args) =>
        {
            if (browser == Browser) Receive(sender, args);
        };
        web.Navigate(ReaderUrl);
    }

    private object State() => new
    {
        diagram = preferences.Diagram.ToString(), preferences.LocalImages, preferences.WebImages, preferences.AutoLoadWeb,
        style = preferences.Style.ToString(), profile = preferences.Current, focus = focused, preferences.ShowToc, preferences.TocOnRight,
        backdrop = preferences.Translucent ? preferences.BodyOpacity : (int?)null,
        theme = ReaderTheme
    };

    private string ReaderTheme => preferences.Theme switch
    {
        ColorMode.Ivory => "ivory",
        ColorMode.Dark => "dark",
        ColorMode.System when Shell.ActualTheme == ElementTheme.Dark => "dark",
        _ => "light"
    };

    private void Send(object data)
    {
        if (ready && !closing) Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(data, Json));
    }

    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Queue<DateTime> restarts = new();

    // The renderer answers each page with "displayed" or "error". Without an answer the tab would stay
    // in the opening state, so automatic updates and F5 would stop for good.
    private void Expect()
    {
        watchdog.Stop();
        if (!closing && pending is not null) watchdog.Start();
    }

    private void RendererStalled()
    {
        watchdog.Stop();
        if (closing || pending is null) return;
        RestartReader("읽기 화면이 응답하지 않아 다시 시작했습니다.");
    }

    // Reuse the path that moves a tab between windows: keep the document, position, search,
    // back stack and watcher, and replace only the WebView2 that hosts the page.
    private void RestartReader(string message)
    {
        if (closing) return;
        var now = DateTime.UtcNow;
        while (restarts.Count > 0 && now - restarts.Peek() > TimeSpan.FromMinutes(2)) restarts.Dequeue();
        if (restarts.Count >= 3)
        {
            watchdog.Stop();
            pending = null;
            opening = false;
            Warn("읽기 화면이 계속 종료되어 더 이상 다시 시작하지 않습니다. 탭을 닫고 문서를 다시 열어 주세요.");
            return;
        }
        restarts.Enqueue(now);
        // A page that never answered is dropped. The page on screen comes back where it was being read.
        watchdog.Stop();
        pending = null;
        opening = changedWhileOpening = false;
        if (current is null) Failed(message);
        DetachBrowser();
        Start(null);
        Warn(message);
    }

    private void Display(PageRequest page)
    {
        Expect();
        Send(new
    {
        kind = "open", id = page.Document.Id, document = new { page.Document.Filename, page.Document.Markdown },
        state = State(), page.Mark, page.Fragment,
        reload = page.Mode is Navigation.Automatic or Navigation.Refresh,
        automatic = page.Mode == Navigation.Automatic
    });
    }

    private void UpdateReader()
    {
        if (current is not null) Send(new { kind = "state", id = current.Id, state = State() });
    }

    private sealed record Message(string Kind, string Id, string? Option = null, int Index = -1,
        string? Target = null, int Count = 0, int Current = 0, int Headings = 0,
        ReadingMark? Mark = null, ReadingMark? Previous = null, bool Visible = false, bool Manual = false, int Serial = 0, bool Retry = false);

    private async void Receive(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closing || args.Source != ReaderUrl || sender.Source != ReaderUrl) return;
        try
        {
            var json = args.WebMessageAsJson;
            if (json.Length > 32768) return;
            var message = JsonSerializer.Deserialize<Message>(json, Json);
            if (message is null) return;
            if (message.Kind == "ready" && message.Id == "" && !ready)
            {
                ready = true;
                UpdateSurfaces();
                if (pending is not null) Display(pending);
                else if (current is not null)
                {
                    pending = new(current, docState.Root, Navigation.Reattach, reading);
                    Display(pending);
                }
                return;
            }
            if (!ready || string.IsNullOrEmpty(message.Id)) return;
            if (message.Kind == "displayed" && pending?.Document.Id == message.Id)
            {
                Displayed(pending, message);
                return;
            }
            if (message.Kind == "error" && pending?.Document.Id == message.Id)
            {
                Failed(pending.Mode == Navigation.Automatic ? UpdateFailure :
                    "문서를 표시하지 못했습니다. 다른 Markdown 파일을 열어 주세요.");
                return;
            }
            if (current is null || current.Id != message.Id) return;
            switch (message.Kind)
            {
                case "position":
                    Remember(message.Mark);
                    break;
                case "visit" when message.Mark is { Valid:true } mark && !opening:
                    docState.Push(mark);
                    break;
                case "link" when message.Target is { Length: >0 and <=4096 }:
                    await FollowLinkAsync(message.Target);
                    break;
                case "drop":
                    OpenDroppedFiles(args.AdditionalObjects);
                    break;
                case "results" when message.Current >= 0 && message.Current <= message.Count:
                    Matches.Text = Query.Text.Length == 0 ? "" : message.Count == 0 ? "결과 없음" : $"{message.Current} / {message.Count}";
                    break;
                case "tocVisibility":
                    TocButton.IsChecked = message.Visible;
                    break;
                case "toggle" when message.Option == "toc":
                    preferences.ShowToc = !preferences.ShowToc;
                    Changed();
                    break;
                case "toggle" when message.Option is "numbers" or "wrap":
                    var p = preferences.Current;
                    preferences.Current = message.Option == "numbers"
                        ? p with { Numbers = !p.Numbers } : p with { Wrap = !p.Wrap };
                    Changed();
                    break;
                case "asset" when message.Index >= 0 && message.Target is { Length: <= 4096 }:
                case "chooseImage" when message.Index >= 0 && message.Target is { Length: <=4096 }:
                    await ProvideImageAsync(current, message);
                    break;
                case "key":
                    switch (message.Option)
                    {
                        case "back": await GoBackAsync(); break;
                        case "F5": await RefreshAsync(); break;
                        case "KeyF": ShowSearch(); break;
                        case "KeyO": PickDocument(); break;
                        case "KeyT" or "KeyW" or "nextTab" or "previousTab":
                            if (Owner.Selected == this) Owner.TabCommand(message.Option);
                            break;
                        case "Escape": Escape(); break;
                        case "F11": ToggleFocus(); break;
                        case "F3": ShowSearch(); Search(1); break;
                        case "previous": ShowSearch(); Search(-1); break;
                    }
                    break;
            }
        }
        catch (JsonException) { }
        catch (Exception ex) { Warn("문서 처리 중 오류가 발생했습니다. " + ex.Message); }
    }

    private (bool, bool, bool) imageOptions;
    private CancellationTokenSource? imageLifetime;
    private readonly Dictionary<string, Task<ImageData>> downloads = new();
    private readonly SemaphoreSlim slots = new(4);

    private void ResetImages()
    {
        imageLifetime?.Cancel();
        imageLifetime?.Dispose();
        imageLifetime = null;
        downloads.Clear();
    }

    private async Task<ImageData> DownloadAsync(Uri url, CancellationToken token)
    {
        await slots.WaitAsync(token);
        try { return await WebImage.DownloadAsync(url, token).ConfigureAwait(false); }
        finally { slots.Release(); }
    }

    private async Task ProvideImageAsync(LocalDocument doc, Message message)
    {
        var token = (imageLifetime ??= new()).Token;
        ImageData? image = null;
        string? error = null;
        string target = message.Target!;
        string? key = null;
        Task<ImageData>? task = null;
        try
        {
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile)
            {
                if (!preferences.WebImages || !(preferences.AutoLoadWeb || message.Manual) || message.Kind != "asset")
                    throw new InvalidDataException("웹 이미지 로딩 차단");
                key = uri.GetLeftPart(UriPartial.Query);
                if (!downloads.TryGetValue(key, out task) || message.Retry && task.IsCompleted)
                    downloads[key] = task = DownloadAsync(uri, token);
                image = await task;
                // Keep in-flight requests shared, with a bounded cache for later duplicates.
                if (!token.IsCancellationRequested && downloads.Count > 16)
                    downloads.Remove(key);
            }
            else
            {
                if (!preferences.LocalImages) return;
                // The document's folder and a file the user picked are trusted. Only the path below them is checked.
                string? chosen = message.Kind == "asset"
                    ? docState.ChosenImages.GetValueOrDefault(target)
                    : await PickAsync(".svg",".png",".jpg",".jpeg",".webp",".gif",".bmp");
                string? path = chosen ?? (message.Kind == "asset" ? doc.ResolveImage(target) : null);
                if (path is null || token.IsCancellationRequested) return;
                image = await LocalDocument.ReadImageAsync(path, chosen is null ? doc.Folder : Path.GetDirectoryName(chosen));
                if (!token.IsCancellationRequested && message.Kind == "chooseImage") docState.ChosenImages[target] = path;
            }
        }
        catch (Exception ex)
        {
            if (key != null && downloads.GetValueOrDefault(key) == task) downloads.Remove(key);
            error = ex is OperationCanceledException ? "다운로드 시간 초과" : ex.GetBaseException() switch
            {
                FileNotFoundException or DirectoryNotFoundException => "파일 없음",
                UnauthorizedAccessException => "접근 권한 부족",
                InvalidDataException invalid => invalid.Message,
                _ => key == null ? "로컬 이미지 경로 또는 접근 권한을 확인하세요." : "네트워크 연결 실패"
            };
        }
        if (!token.IsCancellationRequested && doc == current)
            Send(new { kind = "image", id = doc.Id, message.Index, message.Serial, image, error });
    }
}
