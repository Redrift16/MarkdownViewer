using MarkdownViewer.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.Activation;
using Windows.Graphics;
using Windows.System;

namespace MarkdownViewer.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarkdownViewer");
    private readonly string settingsPath = Path.Combine(DataFolder, "settings.json");
    private readonly Preferences preferences;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private LocalDocument? current;
    private bool ready, started, focused, picking, closing;
    private int request;

    public MainWindow()
    {
        preferences = Preferences.Load(settingsPath);
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ReaderTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MarkdownViewer.ico"));
        var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = new SizeInt32(Math.Min(1340, screen.Width - 40), Math.Min(920, screen.Height - 48));
        AppWindow.MoveAndResize(new RectInt32(screen.X + (screen.Width-size.Width)/2,
            screen.Y + (screen.Height-size.Height)/2, size.Width, size.Height));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.PreferredMinimumWidth = 400;
        ConfigureMenus();
        ConfigureFileCommands();
        historyTimer.Tick += (_, _) => SaveReading();
        Shell.SizeChanged += (_, args) => OpenLabel.Visibility =
            args.NewSize.Width < 560 ? Visibility.Collapsed : Visibility.Visible;
        ApplyPreferences();
        saveTimer.Tick += (_, _) => Save();
        searchTimer.Tick += (_, _) => Search(0);
        Closed += (_, _) =>
        {
            closing = true;
            searchTimer.Stop();
            watcher?.Dispose();
            CancelUpdate();
            SaveReading();
            if (saveTimer.IsEnabled) Save();
            Browser.Close();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (started) return;
        started = true;
        try
        {
            await InitializeReaderAsync();
        }
        catch (Exception ex)
        {
            Busy.Visibility = Visibility.Collapsed;
            Warn("읽기 화면을 시작할 수 없습니다. WebView2 Runtime과 앱 파일을 확인해 주세요. " + ex.Message);
            return;
        }
        if (request == 0 && StartupDocument() is { } path) await OpenAsync(path);
        else if (pending is null) Busy.Visibility = Visibility.Collapsed;
    }

    private static string? StartupDocument()
    {
        var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
        if (activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs file)
            return file.Files.FirstOrDefault()?.Path;

        // Full-trust shell associations and the development EXE also accept a plain path.
        return Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(LocalDocument.IsMarkdown);
    }

    private void Warn(string message)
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
            var picker = new FileOpenPicker(AppWindow.Id);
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

    private async void PickDocument()
    {
        if (await PickAsync(".md",".markdown",".mdown",".mkd") is { } path && !closing)
            await OpenAsync(path);
    }

    private void OpenClicked(object sender, RoutedEventArgs e) => PickDocument();
    private void OpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; PickDocument(); }
    private void TocClicked(object sender, RoutedEventArgs e) => Send(new { kind = "toc", id = current?.Id });
    private void FindClicked(object sender, RoutedEventArgs e) => ShowSearch();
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
        Browser.Focus(FocusState.Programmatic);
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
        Tools.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        Restore.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
        if (FindBar.Visibility == Visibility.Visible) HideSearch();
        UpdateReader();
        Browser.Focus(FocusState.Programmatic);
    }
}
