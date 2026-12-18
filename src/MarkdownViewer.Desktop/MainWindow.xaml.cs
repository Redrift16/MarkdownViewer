using MarkdownViewer.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    private MainWindow? tearOutWindow;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ReaderTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MarkdownViewer.ico"));
        var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = new SizeInt32(Math.Min(1340, screen.Width - 40), Math.Min(920, screen.Height - 48));
        int offset = App.Windows.Count % 5 * 24;
        AppWindow.MoveAndResize(new RectInt32(
            screen.X + Math.Min(screen.Width-size.Width, (screen.Width-size.Width)/2 + offset),
            screen.Y + Math.Min(screen.Height-size.Height, (screen.Height-size.Height)/2 + offset),
            size.Width, size.Height));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.PreferredMinimumWidth = 400;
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
        Attach(view, Tabs.TabItems.Count);
        view.Start(path);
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

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelected();

    private void ShowSelected()
    {
        if (closed || Documents is null || Selected is not { } selected) return;
        foreach (var view in Views)
        {
            if (view != selected && view.Visibility == Visibility.Visible) view.DismissMenus();
            view.Visibility = view == selected ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateTitle();
    }

    internal void UpdateTitle()
    {
        var active = Selected;
        var filename = active?.Filename;
        Title = filename is null ? "MarkdownViewer" : filename + " — MarkdownViewer";
        ReaderTitleBar.Title = filename ?? "MarkdownViewer";
        ReaderTitleBar.Subtitle = filename is null ? "" : "MarkdownViewer";
        ReaderTitleBar.IsBackButtonEnabled = active?.CanGoBack == true;
        Tabs.Visibility = App.Settings.UseTabs && active?.IsFocusedMode != true
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BackRequested(TitleBar sender, object args)
    {
        if (Selected is { } selected) await selected.GoBackAsync();
    }

    private void AddClicked(TabView sender, object args) => Selected?.PickDocument();

    private void TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is DocumentView view) CloseTab(view);
    }

    private void CloseTab(DocumentView view)
    {
        if (Tabs.TabItems.Count == 1) { Close(); return; }
        Remove(view);
        view.ShutDown();
    }

    private void TabKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Tabs.Visibility != Visibility.Visible || Selected is null) return;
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
        if (Tabs.Visibility != Visibility.Visible || Selected is not { } view) return;
        if (command == "KeyT") { view.PickDocument(); return; }
        if (command == "KeyW") { CloseTab(view); return; }
        int count = Tabs.TabItems.Count;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + count + (command == "previousTab" ? -1 : 1)) % count;
        Selected?.FocusDocument();
    }

    private void TearOutWindowRequested(TabView sender, TabViewTabTearOutWindowRequestedEventArgs args)
    {
        // Keep the target until the paired event. Its NewWindowId can be zero on WinUI 2.7.
        tearOutWindow = new MainWindow();
        args.NewWindowId = tearOutWindow.AppWindow.Id;
    }

    private void TearOutRequested(TabView sender, TabViewTabTearOutRequestedEventArgs args)
    {
        var target = tearOutWindow;
        tearOutWindow = null;
        if (target is null) return;
        if (args.Tabs.FirstOrDefault() is TabViewItem { Tag: DocumentView view }) target.MoveHere(view);
        else target.Close();
    }

    private void ExternalDropping(TabView sender, TabViewExternalTornOutTabsDroppingEventArgs args)
    {
        args.AllowDrop = App.Settings.UseTabs && args.Tabs.FirstOrDefault() is TabViewItem { Tag: DocumentView };
    }

    private void ExternalDropped(TabView sender, TabViewExternalTornOutTabsDroppedEventArgs args)
    {
        if (args.Tabs.FirstOrDefault() is TabViewItem { Tag: DocumentView view })
            MoveHere(view, args.DropIndex);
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
