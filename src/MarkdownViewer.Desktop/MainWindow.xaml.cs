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

    // What a tab drag (TabDrag) needs of the windows it passes through.
    internal TabView Strip => Tabs;
    internal bool TabsShown => ShowTabs;
    internal bool IsClosed => closed;
    internal nint Handle { get; }

    public MainWindow()
    {
        InitializeComponent();
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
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
            TabDrag.Finish();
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
        if (!SetForegroundWindow(Handle))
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
        if (Tabs.TabItems.Count > 1) Tabs.SelectionChanged += RevealFirstSelection;
        // The window follows its drag area when that changes size, not when it only moves, as it does while tabs
        // overflow. The old place would stay, over the tabs of a wider window (48).
        Tabs.SizeChanged += (_, _) => { if (!closed && dragRegion is { } region) SetTitleBar(region); };
    }

    // Tabs added before the first layout: TabView selects the right one only after it has loaded, and scrolls to
    // it before the last tabs have their final width, one tab short (48).
    private void RevealFirstSelection(object sender, SelectionChangedEventArgs args)
    {
        Tabs.SelectionChanged -= RevealFirstSelection;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed && Tabs.SelectedItem is { } selected && TabList is ListViewBase list) list.ScrollIntoView(selected);
        });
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
        // Keep tabs clear of the caption buttons, and keep one caption button's width (46 px) to drag the
        // window by even when tabs overflow, as File Explorer does. TabView reserves the footer's desired width.
        double right = Math.Ceiling(AppWindow.TitleBar.RightInset / scale), left = Math.Ceiling(AppWindow.TitleBar.LeftInset / scale);
        CaptionInset.Width = right;
        if (TabFiller.MinWidth != right + DragWidth)
        {
            TabFiller.MinWidth = right + DragWidth;
            MeasureFooter();
        }
        TabIcon.Margin = new Thickness(12 + left, TabIcon.Margin.Top, 6, 0);
        SingleIcon.Margin = new Thickness(12 + left, 0, 6, 0);
    }

    // TabView reserves the width the footer got when it was last measured. Tabs that already overflow leave it
    // next to none, and it never recovers (48). Measure the strip once with room for every tab.
    private void MeasureFooter()
    {
        Tabs.Width = Tabs.ActualWidth + Tabs.TabItems.Count * WidestTab + TabFiller.MinWidth;
        Tabs.UpdateLayout();
        Tabs.ClearValue(FrameworkElement.WidthProperty);
        Tabs.UpdateLayout();
    }

    // TabView's TabViewItemMaxWidth.
    private const double WidestTab = 240;
    private const double DragWidth = 46;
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

    // A new tab opens on the start page, as in a browser.
    private void AddClicked(TabView sender, object args) => AddDocument(null);

    private void TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is DocumentView view) CloseTab(view);
    }

    internal void CloseTab(DocumentView view)
    {
        TabDrag.Finish();
        if (Tabs.TabItems.Count == 1) { Close(); return; }
        Remove(view);
        view.ShutDown();
    }

    private void DocumentKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (sender.Key == VirtualKey.Escape && TabDrag.Finish()) args.Handled = true;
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

    // Shows the page of the tab that TabView will select once this one is gone, or the selected page again.
    internal void ShowNeighbor(DocumentView? leaving)
    {
        int index = leaving is null ? -1 : Tabs.TabItems.IndexOf(leaving.Tab);
        var next = index < 0 ? Tabs.SelectedItem : Tabs.TabItems[index + 1 < Tabs.TabItems.Count ? index + 1 : index - 1];
        if ((next as TabViewItem)?.Tag is not DocumentView shown) return;
        foreach (var view in Views) view.SetActive(view == shown);
    }

    // While a tab is dragged between windows its page is not rendered in each window it passes through: it
    // waits on a blank background and is rendered once, when the drag ends.
    internal void ResumeParked()
    {
        if (closed) return;
        foreach (var view in Views) view.Resume();
    }

    // A window whose tabs were all dragged away stays open until the drag ends: it may be holding the
    // pointer, and a tab pulled out again is carried in it.
    internal void CloseIfEmpty()
    {
        if (!closed && Tabs.TabItems.Count == 0) Close();
    }

    private double PixelScale => Root.XamlRoot?.RasterizationScale ?? GetDpiForWindow(Handle) / 96.0;

    // The tab strip fills the title bar from the top left corner of the client area.
    internal Windows.Foundation.Point FromScreen(PointInt32 point)
    {
        ScreenToClient(Handle, ref point);
        return new(point.X / PixelScale, point.Y / PixelScale);
    }

    internal double StripEnd => Tabs.ActualWidth - CaptionInset.Width;

    internal bool StripContains(PointInt32 screen, double above)
    {
        var point = FromScreen(screen);
        return point.X >= 0 && point.X < StripEnd
            && point.Y >= -above && point.Y < Tabs.ActualHeight + above;
    }

    private ItemsControl? tabList;

    // The list inside TabView, reached from a tab it holds. A window made for a drag has none yet, so it is
    // given a blank tab for a moment.
    internal ItemsControl? TabList
    {
        get
        {
            if (tabList is not null) return tabList;
            if (Tabs.TabItems.FirstOrDefault() is TabViewItem tab) return tabList = ItemsControl.ItemsControlFromItemContainer(tab);
            var blank = new TabViewItem();
            Tabs.TabItems.Add(blank);
            Tabs.UpdateLayout();
            tabList = ItemsControl.ItemsControlFromItemContainer(blank);
            Tabs.TabItems.Remove(blank);
            return tabList;
        }
    }

    // Where tabs of this width can be seen. When they overflow, TabView puts a scroll button at each end.
    internal (double Left, double Right) StripViewport(double width)
    {
        if (TabList is not { } list) return (0, Tabs.ActualWidth);
        double left = list.TransformToVisual(Tabs).TransformPoint(default).X, right = left + list.ActualWidth;
        return Tabs.TabItems.Count * width > list.ActualWidth + 1 ? (left + ScrollButton, right - ScrollButton) : (left, right);
    }

    private const double ScrollButton = 43;

    // Moves the window so that a point of its strip is at a point of the screen.
    internal void MoveTo(PointInt32 screen, double x, double y)
    {
        PointInt32 origin = default;
        ClientToScreen(Handle, ref origin);
        var window = AppWindow.Position;
        PointInt32 next = new(screen.X - (origin.X - window.X) - (int)Math.Round(x * PixelScale),
            screen.Y - (origin.Y - window.Y) - (int)Math.Round(y * PixelScale));
        if (next != window) AppWindow.Move(next);
    }

    // The size to give a window torn out of this one: its size when it is not maximized.
    internal SizeInt32 RestoredSize
    {
        get
        {
            var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
            if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Maximized }
                || !GetWindowPlacement(Handle, ref placement)) return AppWindow.Size;
            return new(placement.Right - placement.Left, placement.Bottom - placement.Top);
        }
    }

    internal void RestoreForDrag()
    {
        SetTransitions(false);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } presenter) presenter.Restore();
    }

    // A cloaked window is not drawn and leaves the taskbar, but keeps its layout and the pointer it holds.
    internal void SetCloak(bool value) => SetAttribute(DWMWA_CLOAK, value);
    internal void SetTransitions(bool value) => SetAttribute(DWMWA_TRANSITIONS_FORCEDISABLED, !value);

    private void SetAttribute(int attribute, bool value)
    {
        int data = value ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, attribute, ref data, sizeof(int));
    }

    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3, DWMWA_CLOAK = 13;

    private struct Placement
    {
        public int Length, Flags, Show, MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref PointInt32 point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref PointInt32 point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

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
            TabDrag.Finish();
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
