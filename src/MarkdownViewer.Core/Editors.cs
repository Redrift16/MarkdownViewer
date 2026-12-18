using System.Diagnostics;

namespace MarkdownViewer.Core;

public static class Editors
{
    public static string? Locate(bool useCode)
    {
        var subpath = useCode ? @"Microsoft VS Code\Code.exe" : @"Zettlr\Zettlr.exe";
        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];
        return roots.Where(Path.IsPathFullyQualified).Select(root => Path.Combine(root, subpath)).FirstOrDefault(File.Exists);
    }

    public static ProcessStartInfo StartInfo(string executable, LocalDocument document)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        info.ArgumentList.Add(document.FullPath);
        info.Environment.Remove("WEBVIEW2_USER_DATA_FOLDER");
        return info;
    }
}
