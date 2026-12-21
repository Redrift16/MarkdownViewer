using System.Security.Cryptography;
using System.Text;

namespace MarkdownViewer.Core;

// Documents named on a command line, in Explorer or in a drop, in the order they were given.
public sealed record LaunchFiles(IReadOnlyList<string> Paths, string? Warning)
{
    public const int Limit = 20;

    // A relative path belongs to the folder the command ran in. Without that folder it is skipped, never guessed.
    public static LaunchFiles From(IEnumerable<string> arguments, string? workingFolder)
    {
        var paths = new List<string>();
        int unresolved = 0, extra = 0;
        foreach (var argument in arguments)
        {
            if (string.IsNullOrWhiteSpace(argument) || !LocalDocument.IsMarkdown(argument)) continue;
            string? path = null;
            try
            {
                if (Path.IsPathFullyQualified(argument)) path = Path.GetFullPath(argument);
                else if (!Path.IsPathRooted(argument) && workingFolder is not null && Path.IsPathFullyQualified(workingFolder))
                    path = Path.GetFullPath(argument, workingFolder);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
            if (path is null) { unresolved++; continue; }
            if (paths.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (paths.Count == Limit) { extra++; continue; }
            paths.Add(path);
        }
        string? warning = null;
        if (extra > 0) warning = $"한 번에 최대 {Limit}개 문서를 엽니다. 나머지 {extra}개는 열지 않았습니다.";
        if (unresolved > 0) warning = (warning is null ? "" : warning + " ") +
            $"경로를 확인할 수 없는 문서 {unresolved}개를 열지 않았습니다. 전체 경로로 다시 열어 주세요.";
        return new(paths, warning);
    }

    // A redirected launch carries only the other process's command line, so that process
    // leaves its working folder here for the instance that receives the activation.
    public static void SaveWorkingFolder(string dataFolder, string commandLine, string workingFolder)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dataFolder, "Launch")).FullName;
        foreach (var old in Directory.EnumerateFiles(folder, "*.txt"))
            if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddMinutes(-2)) File.Delete(old);
        File.WriteAllText(Path.Combine(folder, Key(commandLine)), workingFolder);
    }

    public static string? TakeWorkingFolder(string dataFolder, string commandLine)
    {
        var file = Path.Combine(dataFolder, "Launch", Key(commandLine));
        try
        {
            if (!File.Exists(file)) return null;
            bool fresh = File.GetLastWriteTimeUtc(file) >= DateTime.UtcNow.AddMinutes(-2);
            string folder = File.ReadAllText(file);
            File.Delete(file);
            return fresh && folder.Length <= 32767 ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Key(string commandLine) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(commandLine))) + ".txt";
}
