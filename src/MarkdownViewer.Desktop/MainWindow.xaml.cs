using MarkdownViewer.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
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
    private TabViewItem? pressedTab;
    private bool ShowTabs => App.Settings.UseTabs && Selected?.IsFocusedMode != true;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ReaderTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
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
        Activate();
    }

    internal void BringForward()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    internal Task OpenFileAsync(string path)
    {
        if (closed) return Task.CompletedTask;
        if (Selected is { } view && (!App.Settings.UseTabs || view.IsEmpty)) return view.OpenAsync(path);
        AddDocument(path);
        return Task.CompletedTask;
    }

    private void AddDocument(string? path)
    {
        var view = new DocumentView(this);
        // TabDroppedOutside can report the first item when the strip has scrolled.
        // Capture the header that received the press, including events handled by TabView.
        view.Tab.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => view.Owner.pressedTab = view.Tab), true);
        if (path != null) view.Tab.Header = Path.GetFileName(path);
        Attach(view, Tabs.TabItems.Count);
        view.Start(path);
    }

    // Keep the WebView and its watcher alive when switching tabs. The TabView owns just the strip.
    private void Attach(DocumentView view, int index)
    {
        view.Owner = this;
        view.Tab.HeaderTemplate = (DataTemplate)Root.Resources["TabHeader"];
        view.ApplyPreferences();
        Documents.Children.Add(view);
        Tabs.TabItems.Insert(Math.Clamp(index, 0, Tabs.TabItems.Count), view.Tab);
        FitTabs();
        Tabs.SelectedItem = view.Tab;
        ShowSelected();
    }

    private void Remove(DocumentView view)
    {
        if (pressedTab == view.Tab) pressedTab = null;
        Documents.Children.Remove(view);
        Tabs.TabItems.Remove(view.Tab);
        FitTabs();
        if (Tabs.TabItems.Count > 0 && Selected is null) Tabs.SelectedIndex = 0;
        ShowSelected();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowSelected();
        RevealSelectedTab();
    }

    private void TabStripSizeChanged(object sender, SizeChangedEventArgs args)
    {
        FitTabs();
        RevealSelectedTab();
        UpdateInputRegions();
    }

    private void FitTabs()
    {
        // Exclude the + button and strip padding. If two minimum-width tabs cannot
        // fit, let the active tab use the whole viewport instead of clipping its close button.
        if (Tabs.ActualWidth <= 0) return;
        var width = Math.Clamp(Tabs.ActualWidth - 48, 100, 240);
        foreach (TabViewItem tab in Tabs.TabItems)
        {
            tab.MaxWidth = width;
            tab.MinWidth = Tabs.TabItems.Count > 1 && width < 200 ? width : 100;
        }
    }

    private void RevealSelectedTab()
    {
        // A new tab may not have its final bounds until the strip has been measured.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed && Tabs.Visibility == Visibility.Visible && Selected?.Tab is { IsLoaded: true } tab)
                tab.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        });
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
    private void TitleSizeChanged(object sender, SizeChangedEventArgs args) => UpdateInputRegions();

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
        CaptionInset.Width = Math.Ceiling(AppWindow.TitleBar.RightInset / scale);
        ReaderTitleBar.Padding = new Thickness(Math.Ceiling(AppWindow.TitleBar.LeftInset / scale), 0, 0, 0);
        UpdateInputRegions();
    }

    // The icon, the band above the tabs and any unused space after + remain caption.
    // Only the actual control bounds accept clicks and tab drags, in physical pixels.
    private void UpdateInputRegions()
    {
        if (closed || ReaderTitleBar?.IsLoaded != true) return;
        var scale = Root.XamlRoot.RasterizationScale;
        var regions = new List<RectInt32>(2);
        void Include(FrameworkElement element, double width)
        {
            if (element.Visibility != Visibility.Visible || width <= 0 || element.ActualHeight <= 0) return;
            var point = element.TransformToVisual(Root).TransformPoint(default);
            int x = (int)Math.Floor(point.X * scale), y = (int)Math.Floor(point.Y * scale);
            regions.Add(new RectInt32(x, y, (int)Math.Ceiling((point.X + width) * scale) - x,
                (int)Math.Ceiling((point.Y + element.ActualHeight) * scale) - y));
        }
        Include(Tabs, Tabs.ActualWidth - TabFiller.ActualWidth);
        Include(TitleButtons, TitleButtons.ActualWidth);
        var input = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (regions.Count == 0) input.ClearRegionRects(NonClientRegionKind.Passthrough);
        else input.SetRegionRects(NonClientRegionKind.Passthrough, regions.ToArray());
    }

    internal void UpdateTitle()
    {
        var active = Selected;
        var filename = active?.Filename;
        Title = filename is null ? "MarkdownViewer" : filename + " — MarkdownViewer";
        Tabs.Visibility = ShowTabs ? Visibility.Visible : Visibility.Collapsed;
        SingleTitle.Text = App.Settings.UseTabs ? "" : filename ?? "MarkdownViewer";
        TabListButton.Visibility = ShowTabs ? Visibility.Visible : Visibility.Collapsed;
        TitleButtons.VerticalAlignment = ShowTabs ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        FocusMore.Visibility = ExitFocus.Visibility = active?.IsFocusedMode == true
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateInputRegions();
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

    internal void ShowTabList(FrameworkElement anchor) => TabListButton.Flyout.ShowAt(anchor);

    private void TabListOpening(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (TabViewItem tab in Tabs.TabItems)
        {
            var item = new MenuFlyoutItem { Text = tab.Header.ToString() };
            if (ReferenceEquals(tab, Tabs.SelectedItem)) item.Icon = new SymbolIcon(Symbol.Accept);
            ToolTipService.SetToolTip(item, ToolTipService.GetToolTip(tab));
            item.Click += (_, _) =>
            {
                if (!Tabs.TabItems.Contains(tab)) return;
                Tabs.SelectedItem = tab;
                Selected?.FocusDocument();
            };
            menu.Items.Add(item);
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
        => Selected?.HandleKey(sender.Key, args);

    private void TabKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ShowTabs || Selected is null) return;
        args.Handled = true;
        TabCommand(sender.Key switch
        {
            VirtualKey.T => "KeyT",
            VirtualKey.W => "KeyW",
            _ => sender.Modifiers.HasFlag(VirtualKeyModifiers.Shift) ? "previousTab" : "nextTab"
        });
    }

    internal void TabCommand(string command)
    {
        if (!ShowTabs || Selected is not { } view) return;
        if (command == "KeyT") { view.PickDocument(); return; }
        if (command == "KeyW") { CloseTab(view); return; }
        int count = Tabs.TabItems.Count;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + count + (command == "previousTab" ? -1 : 1)) % count;
        Selected?.FocusDocument();
    }

    // Native tear-out treats dragging the last tab as moving the whole HWND. Use
    // TabView's data drag instead, so only the empty title bar can move the window.
    private const string DraggedTab = "MarkdownViewer.Tab";

    private void TabDragStarting(TabView sender, TabViewTabDragStartingEventArgs args)
    {
        args.Data.Properties.Add(DraggedTab, pressedTab ?? args.Tab);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void TabDroppedOutside(TabView sender, TabViewTabDroppedOutsideEventArgs args)
    {
        if (closed || !ShowTabs || (pressedTab ?? args.Tab).Tag is not DocumentView view || view.Owner != this) return;
        // A fast release can reach TabDroppedOutside before the strip receives DragOver.
        if (GetCursorPos(out var point))
        {
            const uint rootAncestor = 2;
            var handle = GetAncestor(WindowFromPoint(point), rootAncestor);
            var window = App.Windows.FirstOrDefault(w => !w.closed && w.ShowTabs &&
                WinRT.Interop.WindowNative.GetWindowHandle(w) == handle);
            if (window != null && ScreenToClient(handle, ref point))
            {
                double scale = window.Root.XamlRoot.RasterizationScale;
                if (point.Y >= 0 && point.Y < window.ReaderTitleBar.ActualHeight * scale)
                {
                    window.DropTab(view, point.X / scale);
                    return;
                }
            }
        }
        if (Tabs.TabItems.Count < 2) return;
        var target = new MainWindow();
        target.MoveHere(view);
        target.Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint window, ref PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    private DocumentView? IncomingTab(DragEventArgs args) =>
        ShowTabs && args.DataView.Properties.TryGetValue(DraggedTab, out var value) &&
        value is TabViewItem { Tag: DocumentView view } &&
        view.Owner.Tabs.TabItems.Contains(view.Tab) ? view : null;

    private void TabStripDragOver(object sender, DragEventArgs args)
    {
        if (IncomingTab(args) != null) args.AcceptedOperation = DataPackageOperation.Move;
    }

    private void TabStripDrop(object sender, DragEventArgs args)
    {
        if (IncomingTab(args) is not { } view) return;
        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
        DropTab(view, args.GetPosition(Root).X);
    }

    private void DropTab(DocumentView view, double x)
    {
        int index = 0;
        foreach (TabViewItem tab in Tabs.TabItems)
        {
            if (tab.IsLoaded && x < tab.TransformToVisual(Root).TransformPoint(default).X + tab.ActualWidth / 2) break;
            index++;
        }
        if (view.Owner != this)
        {
            MoveHere(view, index);
            Activate();
            return;
        }
        int old = Tabs.TabItems.IndexOf(view.Tab);
        if (old < index) index--;
        if (old < 0 || old == index) return;
        Tabs.TabItems.RemoveAt(old);
        Tabs.TabItems.Insert(index, view.Tab);
        Tabs.SelectedItem = view.Tab;
    }

    internal void MoveHere(DocumentView view, int index = int.MaxValue)
    {
        var source = view.Owner;
        if (source == this || closed || source.closed) return;
        view.DetachBrowser();
        source.Remove(view);
        Attach(view, index);
        view.Start(null);
        // Let the native tab drag finish processing before destroying its source window.
        if (source.Tabs.TabItems.Count == 0)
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
