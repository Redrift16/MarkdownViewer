using MarkdownViewer.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace MarkdownViewer.Desktop;

public sealed partial class MainWindow : Window
{
    internal DocumentView? Selected => (Tabs.SelectedItem as TabViewItem)?.Tag as DocumentView;
    internal IEnumerable<DocumentView> Views => Documents.Children.Cast<DocumentView>();
    private bool waitingForDocument;
    private bool closed;
    private bool ShowTabs => App.Settings.UseTabs && Selected?.IsFocusedMode != true;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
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
        // Keep tabs clear of the caption buttons. The footer's remaining width is the drag region.
        double right = Math.Ceiling(AppWindow.TitleBar.RightInset / scale), left = Math.Ceiling(AppWindow.TitleBar.LeftInset / scale);
        TabFiller.MinWidth = CaptionInset.Width = right;
        TabIcon.Margin = new Thickness(12 + left, TabIcon.Margin.Top, 6, 0);
        SingleIcon.Margin = new Thickness(12 + left, 0, 6, 0);
    }

    private UIElement? dragRegion;

    internal void UpdateTitle()
    {
        var active = Selected;
        var filename = active?.Filename;
        Title = filename is null ? "MarkdownViewer" : filename + " — MarkdownViewer";
        Tabs.Visibility = ShowTabs ? Visibility.Visible : Visibility.Collapsed;
        SingleTitleBar.Visibility = ShowTabs ? Visibility.Collapsed : Visibility.Visible;
        SingleTitle.Text = App.Settings.UseTabs ? "" : filename ?? "MarkdownViewer";
        FocusMore.Visibility = ExitFocus.Visibility = active?.IsFocusedMode == true
            ? Visibility.Visible : Visibility.Collapsed;
        UIElement next = ShowTabs ? TabFiller : SingleTitle;
        if (dragRegion != next)
        {
            dragRegion = next;
            SetTitleBar(next);
        }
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

    private void AddClicked(TabView sender, object args) => Selected?.PickDocument();

    private void TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is DocumentView view) CloseTab(view);
    }

    internal void CloseTab(DocumentView view)
    {
        if (Tabs.TabItems.Count == 1) { Close(); return; }
        Remove(view);
        view.ShutDown();
    }

    private void DocumentKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (App.Settings.UseTabs && sender.Key is VirtualKey.T or VirtualKey.W or VirtualKey.Tab or VirtualKey.F4)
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
        if (command == "KeyT") { view.PickDocument(); return; }
        if (command == "KeyW") { CloseTab(view); return; }
        int count = Tabs.TabItems.Count;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + count + (command == "previousTab" ? -1 : 1)) % count;
        Selected?.FocusDocument();
    }

    private void RequestWindow(TabView sender, TabViewTabTearOutWindowRequestedEventArgs args)
    {
        var target = new MainWindow();
        foreach (var tab in args.Tabs)
            if (tab is TabViewItem { Tag: DocumentView view }) view.DragWindow = new(target);
        args.NewWindowId = target.AppWindow.Id;
    }

    private void TearOut(TabView sender, TabViewTabTearOutRequestedEventArgs args)
    {
        foreach (var tab in args.Tabs)
            if (tab is TabViewItem { Tag: DocumentView view } && view.DragWindow != null &&
                view.DragWindow.TryGetTarget(out var target)) target.MoveHere(view, nativeDrag: true);
    }

    private void CheckDrop(TabView sender, TabViewExternalTornOutTabsDroppingEventArgs args)
        => args.AllowDrop = ShowTabs && args.Tabs.All(tab => tab is TabViewItem { Tag: DocumentView });

    private void ReceiveTabs(TabView sender, TabViewExternalTornOutTabsDroppedEventArgs args)
    {
        int index = args.DropIndex;
        foreach (var tab in args.Tabs)
            if (tab is TabViewItem { Tag: DocumentView view })
            {
                // WinUI can reuse the hidden drag window until the pointer is released.
                view.DragWindow = new(view.Owner);
                MoveHere(view, index++, nativeDrag: true);
            }
    }

    internal void MoveHere(DocumentView view, int index = int.MaxValue, bool nativeDrag = false)
    {
        var source = view.Owner;
        if (source == this || closed || source.closed) return;
        view.DetachBrowser();
        source.Remove(view);
        Attach(view, index);
        view.Start(null);
        // Native tear-out closes the hidden source itself. Menu moves own that lifetime.
        if (!nativeDrag && source.Tabs.TabItems.Count == 0)
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!source.closed && source.Tabs.TabItems.Count == 0) source.Close();
            });
    }

    internal void ApplyPreferences()
    {
        if (!App.Settings.UseTabs)
        {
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
        foreach (var view in Views) view.ApplyPreferences();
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
