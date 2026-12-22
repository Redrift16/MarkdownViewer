using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView : UserControl
{
    private readonly Preferences preferences = App.Settings;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DocumentState docState;
    private LocalDocument? current => docState.Current;
    private string root => docState.Root;
    private ReadingMark reading => docState.Reading;
    private WebView2 Browser = null!;
    private bool ready, focused, picking, closing;
    private int request;

    internal MainWindow Owner { get; set; }
    internal TabViewItem Tab { get; private set; } = new DocumentTab { Header = "시작" };

    // A TabViewItem keeps sending its arrow keys and close requests to the first TabView it was in, and fails
    // once that window has closed. No public API changes this, so another window gets a tab of its own.
    internal void RenewTab()
    {
        var old = Tab;
        Tab = new DocumentTab { Header = old.Header, Tag = this };
        ToolTipService.SetToolTip(Tab, ToolTipService.GetToolTip(old));
        old.Tag = null;
    }
    internal bool IsFocusedMode => focused;
    internal bool IsEmpty => current is null && !opening;
    internal string? Filename => current?.Filename;

    internal DocumentView(MainWindow owner)
    {
        Owner = owner;
        // Menus built below already ask for the current document.
        docState = new(App.History, message => Warn(message));
        InitializeComponent();
        loadingOptions = false;
        Tab.Tag = this;
        ConfigureMenus();
        ConfigureFileCommands();
        Welcome.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateSurfaces());
        Parked.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateSurfaces());
        searchTimer.Tick += (_, _) => Search(0);
        watchdog.Tick += (_, _) => RendererStalled();
        GettingFocus += KeepFocusOnSelectedTab;
    }

    private void ToolsOpening(object sender, object args) => PinButton.Label = PinLabel;

    private string PinLabel => Owner.AlwaysOnTop ? "항상 위 해제" : "항상 위";
    private string TabsLabel => preferences.UseTabs ? "탭 숨기기" : "탭 보기";

    private void PinClicked(object sender, RoutedEventArgs args)
    {
        Owner.AlwaysOnTop = !Owner.AlwaysOnTop;
        Tools.IsOpen = false;
    }

    internal void ShowFocusMenu(FrameworkElement anchor)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        Action? chosen = null;
        void Command(string label, Symbol icon, Action action)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new SymbolIcon(icon) };
            item.Click += (_, _) => chosen = action;
            menu.Items.Add(item);
        }
        var contents = new ToggleMenuFlyoutItem
        {
            Text = TocButton.Label, IsChecked = TocButton.IsChecked == true, IsEnabled = TocButton.IsEnabled
        };
        contents.Click += (_, _) => chosen = ToggleContents;
        menu.Items.Add(contents);
        Command(FindButton.Label, Symbol.Find, ToggleSearch);
        Command("읽기 스타일", Symbol.Font, () => StyleButton.Flyout.ShowAt(anchor));
        Command(SettingsButton.Label, Symbol.Setting, () => ShowSettings(anchor));
        // Same labels as the overflow menu: they name what a click will do (43).
        Command(PinLabel, Symbol.Pin, () => Owner.AlwaysOnTop = !Owner.AlwaysOnTop);
        menu.Items.Add(new MenuFlyoutSeparator());
        Command(OpenButton.Label, Symbol.OpenFile, PickDocument);
        Command(RecentButton.Label, Symbol.Clock, () => RecentButton.Flyout.ShowAt(anchor));
        Command(EditButton.Label, Symbol.Edit, () => EditButton.Flyout.ShowAt(anchor));
        Command(RefreshButton.Label, Symbol.Refresh, () => _ = RefreshAsync());
        menu.Items.Add(new MenuFlyoutSeparator());
        Command(TabsLabel, Symbol.TwoPage, () => SetTabs(!preferences.UseTabs));
        if (preferences.UseTabs)
        {
            Command("다음 탭", Symbol.Forward, () => Owner.TabCommand("nextTab"));
            Command(MoveButton.Label, Symbol.Switch, () => ShowMoveMenu(anchor));
            Command("현재 탭 닫기", Symbol.Cancel, () => Owner.CloseTab(this));
        }
        // Finish closing the first popup before handing focus to a picker, flyout or another tab.
        menu.Closed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closing && focused && Owner.Selected == this) chosen?.Invoke();
        });
        menu.ShowAt(anchor);
    }

    private void MoveClicked(object sender, RoutedEventArgs args)
        => ShowMoveMenu(Tools);

    private void ShowMoveMenu(FrameworkElement anchor)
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
            menu.ShowAt(anchor);
        });
    }

    internal void Start(string? path)
    {
        var browser = new WebView2 { AllowDrop = true, DefaultBackgroundColor = PageColor };
        // WebView2 paints the theme page color behind its content even when DefaultBackgroundColor is transparent
        // (microsoft-ui-xaml #6527). It reads that color from this resource and adds the brush only when it is
        // missing. A transparent brush lets the window backdrop, not the XAML below, show through the reader (46).
        browser.Resources["BrushForThemeBackgroundColor"] =
            new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Browser = browser;
        AutomationProperties.SetName(browser, "문서 읽기 영역");
        if (path is not null)
        {
            Welcome.Visibility = Visibility.Collapsed;
            _ = OpenAsync(path);
        }
        // During a tear-out the new HWND may not have a XamlRoot yet. Creating the
        // controller too early sends keyboard and mouse focus back to the old window.
        browser.Loaded += BrowserLoaded;
        UpdateSurfaces();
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
        ResetImages();
        Browser.Close();
        BrowserHost.Children.Clear();
    }

    private bool parked;

    // A tab carried between windows during a drag has no WebView2 until the drag ends: each window it passed
    // through would otherwise create one and render the page again. Resume renders it once in its last window.
    internal void Park()
    {
        parked = true;
        Parked.Visibility = Visibility.Visible;
    }

    internal void Resume()
    {
        if (!parked || closing) return;
        parked = false;
        bool hadFocus = ResumeButton.FocusState != FocusState.Unfocused;
        Parked.Visibility = Visibility.Collapsed;
        Start(null);
        if (hadFocus && Owner.Selected == this) FocusDocument();
    }

    private void ResumeClicked(object sender, RoutedEventArgs args) => Resume();

    internal void ShutDown()
    {
        closing = true;
        searchTimer.Stop();
        watchdog.Stop();
        CancelUpdate();
        docState.Close();
        ResetImages();
        Browser.Close();
        Tab.Tag = null;
    }

    private bool active = true;

    // Switching tabs changes only the opacity of the whole view. Collapsing it would blank the WebView2
    // until it presents a new frame, and disabling it played the toolbar's disabled-to-enabled transition
    // on every switch, which showed as a flash. Pointer input, keyboard focus and UI Automation skip
    // the hidden views instead, and their WebView2 is asked to keep less memory.
    internal void SetActive(bool value)
    {
        if (active == value) return;
        active = value;
        if (!value) DismissMenus();
        Opacity = value ? 1 : 0;
        IsHitTestVisible = value;
        ApplyMemoryTarget();
    }

    private void ApplyMemoryTarget()
    {
        if (!closing && Browser?.CoreWebView2 is { } web) web.MemoryUsageTargetLevel =
            active ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    private void KeepFocusOnSelectedTab(UIElement sender, GettingFocusEventArgs args)
    {
        if (active || args.Cancel) return;
        if (Owner.Selected?.Tab is { Visibility: Visibility.Visible } tab && tab != args.NewFocusedElement && args.TrySetNewFocusedElement(tab)) return;
        args.TryCancel();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ViewPeer(this);

    private sealed class ViewPeer(DocumentView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override IList<AutomationPeer>? GetChildrenCore() => owner.active ? base.GetChildrenCore() : null;
        protected override bool IsOffscreenCore() => !owner.active || base.IsOffscreenCore();
    }

    private void DismissMenus()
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
    private void TocClicked(object sender, RoutedEventArgs e) => ToggleContents();
    private void ToggleContents() => Send(new { kind = "toc", id = current?.Id });
    private void FindClicked(object sender, RoutedEventArgs e)
        => ToggleSearch();

    private void ToggleSearch()
    {
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        else ShowSearch();
    }

    internal async void HandleKey(VirtualKey key, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        switch (key)
        {
            case VirtualKey.O: PickDocument(); break;
            case VirtualKey.F: ShowSearch(); break;
            case VirtualKey.F11: ToggleFocus(); break;
            case VirtualKey.Left: await GoBackAsync(); break;
            case VirtualKey.F5 when parked: Resume(); break;
            case VirtualKey.F5: await RefreshAsync(); break;
            case VirtualKey.Escape when FindBar.Visibility == Visibility.Visible || focused: Escape(); break;
            default: args.Handled = false; break;
        }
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
    internal void ToggleFocus()
    {
        if (current is null) return;
        focused = !focused;
        Owner.UpdateTitle();
        Tools.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        UpdateReader();
        Browser.Focus(FocusState.Programmatic);
    }
}
