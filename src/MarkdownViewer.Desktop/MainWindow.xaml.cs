using MarkdownViewer.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using TabViews;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace MarkdownViewer.Desktop;

public sealed partial class MainWindow : Window, ITabWindow
{
    internal DocumentView? Selected => (Tabs.SelectedItem as TabViewItem)?.Tag as DocumentView;
    internal IEnumerable<DocumentView> Views => Documents.Children.Cast<DocumentView>();
    private bool waitingForDocument;
    private bool closed;
    private bool ShowTabs => App.Settings.UseTabs && Selected?.IsFocusedMode != true;

    // Drags tabs along the strip and between windows, and keeps the strip clear of the caption buttons (50).
    private readonly TabStrip strip;

    public MainWindow()
    {
        InitializeComponent();
        strip = new TabStrip(this, Tabs);
        // Caption buttons of the standard height sit in the 40 px tab strip, as in Notepad and Terminal.
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MarkdownViewer.ico"));
        var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = new SizeInt32(Math.Min(1340, screen.Width - 40), Math.Min(920, screen.Height - 48));
        int offset = App.Windows.Count % 5 * 24;
        AppWindow.MoveAndResize(new RectInt32(
            screen.X + Math.Min(screen.Width-size.Width, (screen.Width-size.Width)/2 + offset),
            screen.Y + Math.Min(screen.Height-size.Height, (screen.Height-size.Height)/2 + offset),
            size.Width, size.Height));
        App.Windows.Add(this);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated || closed) return;
            App.Windows.Remove(this);
            App.Windows.Add(this);
        };
        Closed += (_, _) =>
        {
            closed = true;
            TabStrip.EndDrag();
            if (Root.XamlRoot is { } root) root.Changed -= RootChanged;
            foreach (var view in Views.ToArray()) view.ShutDown();
            App.Closed(this);
        };
        ApplyPreferences();
    }

    internal async void Start(string? path)
    {
        waitingForDocument = path != null;
        AddDocument(path);
        if (path is null) Activate();
        else if (waitingForDocument)
        {
            // Keep the shell reachable even if WebView2 initialization stalls.
            await Task.Delay(TimeSpan.FromSeconds(4));
            Reveal();
        }
    }

    internal void Reveal()
    {
        if (closed || !waitingForDocument) return;
        waitingForDocument = false;
        BringForward();
    }

    internal void BringForward()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore(true);
        Activate();
        if (!SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)))
            AppWindow.MoveInZOrderAtTop();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    internal Task OpenFileAsync(string path)
    {
        if (closed) return Task.CompletedTask;
        if (Selected is { } view && (!App.Settings.UseTabs || view.IsEmpty)) return view.OpenAsync(path);
        AddDocument(path);
        return Task.CompletedTask;
    }

    internal void OpenLink(string path, string scope, string? fragment)
    {
        var target = App.Settings.UseTabs ? this : new MainWindow();
        target.AddDocument(path, scope, fragment);
        target.BringForward();
    }

    private void AddDocument(string? path, string? scope = null, string? fragment = null)
    {
        var view = new DocumentView(this);
        if (path != null) view.Tab.Header = Path.GetFileName(path);
        Attach(view, Tabs.TabItems.Count);
        view.Start(scope is null ? path : null);
        if (scope != null && path != null) _ = view.OpenLinkAsync(path, scope, fragment);
    }

    // Keep the WebView and its watcher alive when switching tabs. The TabView owns just the strip.
    private void Attach(DocumentView view, int index)
    {
        view.Owner = this;
        view.ApplyPreferences();
        Documents.Children.Add(view);
        Tabs.TabItems.Insert(Math.Clamp(index, 0, Tabs.TabItems.Count), view.Tab);
        Tabs.SelectedItem = view.Tab;
        ShowSelected();
    }

    private void Remove(DocumentView view)
    {
        Documents.Children.Remove(view);
        Tabs.TabItems.Remove(view.Tab);
        if (Tabs.TabItems.Count > 0 && Selected is null) Tabs.SelectedIndex = 0;
        ShowSelected();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowSelected();
    }

    private void ShowSelected()
    {
        if (closed || Documents is null || Selected is not { } selected) return;
        foreach (var view in Views) view.SetActive(view == selected);
        UpdateTitle();
    }

    private void TitleBarLoaded(object sender, RoutedEventArgs args)
    {
        Root.XamlRoot.Changed += RootChanged;
        LayoutTitleBar();
    }

    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => LayoutTitleBar();

    private void LayoutTitleBar()
    {
        if (closed || !ReaderTitleBar.IsLoaded) return;
        var scale = ReaderTitleBar.XamlRoot.RasterizationScale;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            int width = (int)Math.Ceiling(440 * scale), height = (int)Math.Ceiling(400 * scale);
            if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
            if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
        }
        double left = Math.Ceiling(AppWindow.TitleBar.LeftInset / scale);
        CaptionInset.Width = Math.Ceiling(AppWindow.TitleBar.RightInset / scale);
        TabIcon.Margin = new Thickness(12 + left, TabIcon.Margin.Top, 6, 0);
        SingleIcon.Margin = new Thickness(12 + left, 0, 6, 0);
    }

    internal void UpdateTitle()
    {
        var active = Selected;
        var filename = active?.Filename;
        Title = filename is null ? "MarkdownViewer" : filename + " — MarkdownViewer";
        if (!ShowTabs && strip.IsVisible) SetTitleBar(SingleTitle);
        strip.IsVisible = ShowTabs;
        SingleTitleBar.Visibility = ShowTabs ? Visibility.Collapsed : Visibility.Visible;
        SingleTitle.Text = App.Settings.UseTabs ? "" : filename ?? "MarkdownViewer";
        FocusMore.Visibility = ExitFocus.Visibility = active?.IsFocusedMode == true
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FocusMoreClicked(object sender, RoutedEventArgs args) => Selected?.ShowFocusMenu(FocusMore);
    private void ExitFocusClicked(object sender, RoutedEventArgs args) => Selected?.ToggleFocus();

    internal bool AlwaysOnTop
    {
        get => AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
        set
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = value;
        }
    }

    // A new tab opens on the start page, as in a browser.
    private void AddClicked(TabView sender, object args) => AddDocument(null);

    private void TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is DocumentView view) CloseTab(view);
    }

    internal void CloseTab(DocumentView view)
    {
        TabStrip.EndDrag();
        if (Tabs.TabItems.Count == 1) { Close(); return; }
        Remove(view);
        view.ShutDown();
    }

    private void DocumentKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (sender.Key == VirtualKey.Escape && TabStrip.EndDrag()) args.Handled = true;
        else if (App.Settings.UseTabs && sender.Key is VirtualKey.T or VirtualKey.W or VirtualKey.Tab or VirtualKey.F4)
        {
            args.Handled = true;
            TabCommand(sender.Key switch
            {
                VirtualKey.T => "KeyT",
                VirtualKey.Tab => sender.Modifiers.HasFlag(VirtualKeyModifiers.Shift) ? "previousTab" : "nextTab",
                _ => "KeyW"
            });
        }
        else Selected?.HandleKey(sender.Key, args);
    }

    internal void TabCommand(string command)
    {
        if (!App.Settings.UseTabs || Selected is not { } view) return;
        if (command == "KeyT") { AddDocument(null); return; }
        if (command == "KeyW") { CloseTab(view); return; }
        int count = Tabs.TabItems.Count;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + count + (command == "previousTab" ? -1 : 1)) % count;
        Selected?.FocusDocument();
    }

    TabStrip ITabWindow.Strip => strip;
    ITabWindow ITabWindow.CreateWindow() => new MainWindow();

    MovableTab ITabWindow.ReceiveTab(MovableTab tab, int index)
    {
        var view = (DocumentView)tab.Tag;
        MoveHere(view, index, carried: true);
        return view.Tab;
    }

    // The page of the tab that is selected next, before the dragged one leaves.
    void ITabWindow.ShowPage(MovableTab tab)
    {
        foreach (var view in Views) view.SetActive(view.Tab == tab);
    }

    // While a tab is dragged between windows its page is not rendered in each window it passes through: it
    // waits on a blank background and is rendered once, when the drag ends.
    void ITabWindow.DragEnded()
    {
        if (closed) return;
        foreach (var view in Views) view.Resume();
    }

    private void CloseIfEmpty()
    {
        if (!closed && Tabs.TabItems.Count == 0) Close();
    }

    internal void MoveHere(DocumentView view, int index = int.MaxValue, bool carried = false)
    {
        var source = view.Owner;
        if (source == this || closed || source.closed) return;
        view.DetachBrowser();
        source.Remove(view);
        view.RenewTab();
        Attach(view, index);
        if (carried) view.Park();
        else
        {
            view.Start(null);
            if (source.Tabs.TabItems.Count == 0)
                DispatcherQueue.TryEnqueue(() => source.CloseIfEmpty());
        }
    }

    internal void ApplyPreferences()
    {
        if (!App.Settings.UseTabs)
        {
            TabStrip.EndDrag();
            foreach (var other in Views.Where(v => v != Selected).ToArray())
            {
                var window = new MainWindow();
                window.MoveHere(other);
                window.Activate();
            }
        }
        Root.RequestedTheme = App.Settings.Theme switch
        {
            ColorMode.System => ElementTheme.Default,
            ColorMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Light
        };
        UpdateTitle();
        ApplyCaptionTheme();
        ApplyBackdrop();
        foreach (var view in Views) view.ApplyPreferences();
    }

    private WindowBackdrop? backdrop;

    private void ApplyBackdrop()
    {
        var kind = App.Settings.Backdrop;
        if (kind == backdrop) return;
        backdrop = kind;
        SystemBackdrop = kind switch
        {
            WindowBackdrop.Mica => new MicaBackdrop(),
            WindowBackdrop.MicaAlt => new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt },
            WindowBackdrop.Acrylic => new DesktopAcrylicBackdrop(),
            _ => null
        };
        SolidBackground.Visibility = kind == WindowBackdrop.None ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ThemeChanged(FrameworkElement sender, object args)
    {
        if (Documents is null || closed) return;
        ApplyCaptionTheme();
        foreach (var view in Views) view.ApplyPreferences();
    }

    private void ApplyCaptionTheme()
    {
        if (ReaderTitleBar is null) return;
        var caption = AppWindow.TitleBar;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        bool system = App.Settings.Theme == ColorMode.System;
        ReaderTitleBar.Background = system ? null : new SolidColorBrush(dark
            ? Color.FromArgb(255,32,32,32) : Color.FromArgb(255,249,249,249));
        caption.ButtonForegroundColor = system ? null : dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        caption.ButtonInactiveForegroundColor = system ? null : dark ? Microsoft.UI.Colors.LightGray : Microsoft.UI.Colors.DimGray;
    }
}
