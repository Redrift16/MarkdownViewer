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
        var queue = DispatcherQueue.GetForCurrentThread();
        var key = Path.GetFileName(DataFolder);
        instance = AppInstance.FindOrRegisterForKey(key);
        if (!instance.IsCurrent)
        {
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
            instance.Activated += (_, next) => queue.TryEnqueue(() => Launch(DocumentPath(next)));
        Launch(DocumentPath(activation) ?? Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(LocalDocument.IsMarkdown));
    }

    private static void Launch(string? path)
    {
        if (path != null && Settings.UseTabs && Windows.LastOrDefault(w => w.Selected != null) is { } active)
        {
            active.BringForward();
            _ = active.OpenFileAsync(path);
        }
        else new MainWindow().Start(path);
    }

    private static string? DocumentPath(AppActivationArguments activation)
    {
        if (activation.Data is IFileActivatedEventArgs files) return files.Files.FirstOrDefault()?.Path;
        // A redirected full-trust launch carries the other process's command line.
        if (activation.Data is not ILaunchActivatedEventArgs { Arguments.Length: > 0 } launch) return null;
        var argv = CommandLineToArgvW(launch.Arguments, out var count);
        if (argv == IntPtr.Zero) return null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                string? arg = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                if (arg is not null && LocalDocument.IsMarkdown(arg)) return arg;
            }
            return null;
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
        var app = (App)Current;
        if (Windows.Count == 0 && app.saveTimer.IsEnabled) app.Save();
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
