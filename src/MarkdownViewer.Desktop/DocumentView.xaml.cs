using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView : UserControl
{
    private readonly Preferences preferences = App.Settings;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private LocalDocument? current;
    private WebView2 Browser = null!;
    private bool ready, focused, picking, closing;
    private int request;

    internal MainWindow Owner { get; set; }
    internal TabViewItem Tab { get; } = new() { Header = "시작" };
    internal bool CanGoBack => back.Count > 0;
    internal bool IsFocusedMode => focused;
    internal bool IsEmpty => current is null && !opening;
    internal string? Filename => current?.Filename;

    internal DocumentView(MainWindow owner)
    {
        Owner = owner;
        InitializeComponent();
        Tab.Tag = this;
        ConfigureMenus();
        ConfigureFileCommands();
        historyTimer.Tick += (_, _) => SaveReading();
        Shell.SizeChanged += (_, args) => OpenLabel.Visibility =
            args.NewSize.Width < 560 ? Visibility.Collapsed : Visibility.Visible;
        searchTimer.Tick += (_, _) => Search(0);
    }

    private void MoveClicked(object sender, RoutedEventArgs args)
    {
        Tools.IsOpen = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || Owner.Selected != this || !preferences.UseTabs) return;
            var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
            Action? moveTab = null;
            var separate = new MenuFlyoutItem { Text = "새 창으로 이동", IsEnabled = Owner.Views.Count() > 1 };
            separate.Click += (_, _) => moveTab = () =>
            {
                var window = new MainWindow();
                window.MoveHere(this);
                window.Activate();
            };
            menu.Items.Add(separate);
            foreach (var window in App.Windows.Where(w => w != Owner && w.Selected != null))
            {
                var move = new MenuFlyoutItem { Text = $"다른 창으로 이동 · {window.Selected!.Filename ?? "시작"}" };
                move.Click += (_, _) => moveTab = () =>
                {
                    if (!App.Windows.Contains(window)) return;
                    window.MoveHere(this);
                    window.BringForward();
                };
                menu.Items.Add(move);
            }
            // Let WinUI restore focus to the toolbar before moving the entire document view.
            menu.Closed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (!closing && Owner.Selected == this && preferences.UseTabs) moveTab?.Invoke();
            });
            menu.ShowAt(Tools);
        });
    }

    internal void Start(string? path)
    {
        var browser = new WebView2 { AllowDrop = true };
        Browser = browser;
        AutomationProperties.SetName(browser, "문서 읽기 영역");
        if (path is not null)
        {
            Welcome.Visibility = Visibility.Collapsed;
            Tab.Header = Path.GetFileName(path);
            _ = OpenAsync(path);
        }
        // During a tear-out the new HWND may not have a XamlRoot yet. Creating the
        // controller too early sends keyboard and mouse focus back to the old window.
        browser.Loaded += BrowserLoaded;
        BrowserHost.Children.Add(browser);
    }

    private async void BrowserLoaded(object sender, RoutedEventArgs args)
    {
        var browser = (WebView2)sender;
        browser.Loaded -= BrowserLoaded;
        if (browser != Browser || closing) return;
        try { await InitializeReaderAsync(browser); }
        catch (Exception ex)
        {
            if (!closing && browser == Browser) Failed("읽기 화면을 시작할 수 없습니다. WebView2 Runtime과 앱 파일을 확인해 주세요. " + ex.Message);
        }
    }

    // The WebView2 controller routes input to the HWND it was created for.
    // Keep the document, mark, search, back stack and watcher, but replace the controller.
    internal void DetachBrowser()
    {
        DismissMenus();
        ready = false;
        Browser.Close();
        BrowserHost.Children.Clear();
    }

    internal void ShutDown()
    {
        closing = true;
        searchTimer.Stop();
        watcher?.Dispose();
        CancelUpdate();
        SaveReading();
        Browser.Close();
        Tab.Tag = null;
    }

    internal void DismissMenus()
    {
        settings.Hide();
        Tools.IsOpen = false;
        StyleButton.Flyout.Hide();
        RecentButton.Flyout.Hide();
        EditButton.Flyout.Hide();
    }

    internal void Warn(string message)
    {
        if (closing) return;
        Warning.Message = message;
        Warning.IsOpen = true;
    }

    private async Task<string?> PickAsync(params string[] filters)
    {
        if (picking) return null;
        picking = true;
        try
        {
            var picker = new FileOpenPicker(Owner.AppWindow.Id);
            foreach (var filter in filters) picker.FileTypeFilter.Add(filter);
            return (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception ex)
        {
            Warn("파일 선택기를 열지 못했습니다. " + ex.Message);
            return null;
        }
        finally { picking = false; }
    }

    internal async void PickDocument()
    {
        if (await PickAsync(".md",".markdown",".mdown",".mkd") is { } path && !closing)
            await Owner.OpenFileAsync(path);
    }

    private void OpenClicked(object sender, RoutedEventArgs e) => PickDocument();
    private void OpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; PickDocument(); }
    private void TocClicked(object sender, RoutedEventArgs e) => Send(new { kind = "toc", id = current?.Id });
    private void FindClicked(object sender, RoutedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        else ShowSearch();
    }
    private void FindKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; ShowSearch(); }
    private void FocusKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; ToggleFocus(); }
    private void EscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible || focused) { e.Handled = true; Escape(); }
    }

    private void ShowSearch()
    {
        if (current is null) return;
        FindBar.Visibility = Visibility.Visible;
        Query.Focus(FocusState.Programmatic);
        Query.SelectAll();
    }

    internal void FocusDocument()
    {
        if (FindBar.Visibility == Visibility.Visible) Query.Focus(FocusState.Programmatic);
        else if (current is null) WelcomeOpen.Focus(FocusState.Programmatic);
        else Browser.Focus(FocusState.Programmatic);
    }

    private void Search(int step, bool preservePosition = false)
    {
        searchTimer.Stop();
        if (current is not null) Send(new { kind = "search", id = current.Id, query = Query.Text, step, preservePosition });
    }

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        searchTimer.Stop();
        searchTimer.Start();
    }

    private void QueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.F3)) return;
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        Search(shift.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? -1 : 1);
        e.Handled = true;
    }

    private void CloseSearch(object sender, RoutedEventArgs e) => HideSearch();
    private void PreviousMatch(object sender, RoutedEventArgs e) => Search(-1);
    private void NextMatch(object sender, RoutedEventArgs e) => Search(1);
    private void HideSearch()
    {
        FindBar.Visibility = Visibility.Collapsed;
        Query.Text = Matches.Text = "";
        Search(0);
        if (Owner.Selected == this) Browser.Focus(FocusState.Programmatic);
    }

    private void Escape()
    {
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        else if (focused) ToggleFocus();
    }

    private void FocusClicked(object sender, RoutedEventArgs args) => ToggleFocus();
    private void ToggleFocus()
    {
        if (current is null) return;
        focused = !focused;
        Owner.UpdateTitle();
        Tools.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        Restore.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        UpdateReader();
        Browser.Focus(FocusState.Programmatic);
    }
}
