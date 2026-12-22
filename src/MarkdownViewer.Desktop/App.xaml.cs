using MarkdownViewer.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.Activation;

namespace MarkdownViewer.Desktop;

public partial class App : Application
{
    private const string InstanceKey = "MarkdownViewer";
    internal static readonly string DataFolder =
#if DEBUG
        Environment.GetEnvironmentVariable("MARKDOWNVIEWER_TEST_PROFILE") == "1" ?
            Path.Combine(AppContext.BaseDirectory, "TestProfile") :
#endif
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstanceKey);
    private static readonly string SettingsPath = Path.Combine(DataFolder, "settings.json");
    internal static readonly Preferences Settings = Preferences.Load(SettingsPath);
    internal static readonly ReadingHistory History = new(Path.Combine(DataFolder, "reading.json"));
    internal static readonly List<MainWindow> Windows = [];
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private AppInstance? instance;

    public App()
    {
        InitializeComponent();
        saveTimer.Tick += (_, _) => Save();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (IsDuplicateSelection(activation))
        {
            Exit();
            return;
        }
        var queue = DispatcherQueue.GetForCurrentThread();
        var key = Path.GetFileName(DataFolder);
        instance = AppInstance.FindOrRegisterForKey(key);
        if (!instance.IsCurrent)
        {
            try
            {
                if (activation.Data is ILaunchActivatedEventArgs { Arguments.Length: > 0 } launch)
                    LaunchFiles.SaveWorkingFolder(DataFolder, launch.Arguments, Environment.CurrentDirectory);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try
            {
                AllowSetForegroundWindow(instance.ProcessId);
                await instance.RedirectActivationToAsync(activation);
                Exit();
                return;
            }
            catch (Exception)
            {
                // The previous instance may have closed during redirection. Open locally.
                instance = AppInstance.FindOrRegisterForKey(key);
            }
        }
        if (instance.IsCurrent)
            instance.Activated += (_, next) =>
            {
                // Read the paths before this handler returns. A redirected file activation holds storage
                // items owned by the redirecting process, which exits as soon as the handler completes.
                var documents = Documents(next, redirected: true);
                queue.TryEnqueue(() => Open(documents));
            };
        var files = Documents(activation, redirected: false);
        if (files.Paths.Count == 0 && files.Warning is null)
            files = LaunchFiles.From(Environment.GetCommandLineArgs().Skip(1), Environment.CurrentDirectory);
        Open(files);
    }

    // Open each document as a tab of the active window, or each in its own window when tabs are off.
    // A drop keeps its window: the first document replaces the page there, as a single file always did.
    internal static void Open(LaunchFiles files, MainWindow? into = null)
    {
        MainWindow? window = into ?? (Settings.UseTabs ? Windows.LastOrDefault(w => w.Selected != null) : null);
        if (window is not null && into is null && files.Paths.Count > 0) window.BringForward();
        for (int i = 0; i < files.Paths.Count; i++)
        {
            if (window is null)
            {
                window = new MainWindow();
                window.Start(files.Paths[i]);
            }
            else if (i == 0 || Settings.UseTabs) _ = window.OpenFileAsync(files.Paths[i]);
            else (window = new MainWindow()).Start(files.Paths[i]);
        }
        if (window is null) (window = new MainWindow()).Start(null);
        if (files.Warning is not null) window.Selected?.Warn(files.Warning);
    }

    // Opening several selected files starts one process per file, and each process's file activation
    // carries the whole selection. Only the process started for the first file delivers it; the others
    // leave before registering or redirecting, so every file opens once.
    private static bool IsDuplicateSelection(AppActivationArguments activation)
    {
        try
        {
            if (activation.Data is not IFileActivatedEventArgs { Files.Count: > 1 } files) return false;
            var own = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault();
            if (string.IsNullOrEmpty(own) || files.Files[0].Path is not { Length: > 0 } first) return false;
            return !string.Equals(Path.GetFullPath(own), Path.GetFullPath(first), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or COMException)
        {
            return false;
        }
    }

    private LaunchFiles Documents(AppActivationArguments activation, bool redirected)
    {
        if (activation.Data is IFileActivatedEventArgs files)
            return LaunchFiles.From(files.Files.Select(file => file.Path), null);
        if (activation.Data is not ILaunchActivatedEventArgs { Arguments.Length: > 0 } launch) return new([], null);
        // A redirected full-trust launch carries the other process's command line, not its working folder.
        string? folder = redirected ? LaunchFiles.TakeWorkingFolder(DataFolder, launch.Arguments) : Environment.CurrentDirectory;
        var argv = CommandLineToArgvW(launch.Arguments, out var count);
        if (argv == IntPtr.Zero) return new([], null);
        try
        {
            var arguments = new List<string>();
            for (int i = 0; i < count; i++)
                if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) is { } arg) arguments.Add(arg);
            return LaunchFiles.From(arguments, folder);
        }
        finally { LocalFree(argv); }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    internal static void ChangeSettings()
    {
        foreach (var window in Windows.ToArray()) window.ApplyPreferences();
        var timer = ((App)Current).saveTimer;
        timer.Stop();
        timer.Start();
    }

    internal static void Closed(MainWindow window)
    {
        Windows.Remove(window);
        // During a tab drag a window without tabs may be kept open. Close it with the last reading window.
        if (Windows.Count > 0 && Windows.All(w => w.Selected is null))
            foreach (var empty in Windows.ToArray()) if (Windows.Contains(empty)) empty.Close();
        var app = (App)Current;
        if (Windows.Count == 0 && app.saveTimer.IsEnabled) app.Save();
    }

    // After a tab drag ends, render the tabs that waited while carried and close the windows they left.
    internal static void FinishCarry()
    {
        foreach (var window in Windows.ToArray()) window.ResumeParked();
        foreach (var window in Windows.ToArray()) window.CloseIfEmpty();
    }

    private void Save()
    {
        saveTimer.Stop();
        try { Settings.Save(SettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Windows.LastOrDefault()?.Selected?.Warn("설정을 저장할 수 없습니다. " + ex.Message);
        }
    }
}
