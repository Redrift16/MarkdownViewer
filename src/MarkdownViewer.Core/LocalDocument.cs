using System.Runtime.InteropServices;
using System.Text;

namespace MarkdownViewer.Core;

public sealed record ImageData(string Mime, string Content);

public sealed class DocumentTooLargeException() : IOException(
    $"문서가 너무 큽니다. {LocalDocument.MaximumBytes / (1024 * 1024)} MB 이하의 Markdown 파일을 열 수 있습니다.");

public sealed class LocalDocument
{
    public string Filename { get; }
    public string FullPath { get; }
    public string Folder => Path.GetDirectoryName(FullPath)!;
    public string Markdown { get; }
    public string Id { get; } = Guid.NewGuid().ToString("N");

    private LocalDocument(string path, string markdown)
    {
        Filename = Path.GetFileName(path);
        FullPath = path;
        Markdown = markdown;
    }

    // Long technical documents are well under 1 MB. Beyond this the renderer stalls and the JSON message grows unbounded.
    public const int MaximumBytes = 8 * 1024 * 1024;

    public static bool IsMarkdown(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown" or ".mdown" or ".mkd";

    public static async Task<LocalDocument> OpenAsync(string path, CancellationToken token = default)
    {
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':') || !IsMarkdown(path))
            throw new InvalidDataException("로컬 Markdown 파일을 선택해 주세요.");
        try
        {
            await using var stream = OpenRead(path);
            if (stream.Length > MaximumBytes) throw new DocumentTooLargeException();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            var buffer = new char[MaximumBytes + 1];
            int length = 0, read;
            // The file may grow while it is read. UTF-8 never decodes to more chars than bytes.
            while (length < buffer.Length && (read = await reader.ReadAsync(buffer.AsMemory(length), token)) > 0) length += read;
            if (length > MaximumBytes || stream.Position > MaximumBytes) throw new DocumentTooLargeException();
            var text = new string(buffer, 0, length);
            if (text.Contains('\0')) throw new InvalidDataException("텍스트 문서를 선택해 주세요.");
            return new(path, text.TrimStart('\uFEFF'));
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException("문서 인코딩을 확인해 주세요. UTF-8 또는 BOM이 있는 유니코드 문서를 열 수 있습니다.", e);
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);

    public string ResolveImage(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Length > 4096) throw new InvalidDataException();
        if (target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || !uri.IsFile || uri.Host != "")
                throw new InvalidDataException();
            target = uri.LocalPath;
        }
        else target = Uri.UnescapeDataString(target.Split('?')[0]);
        if (target.StartsWith(@"\\") || target.StartsWith("//") ||
            Path.IsPathRooted(target) && !Path.IsPathFullyQualified(target)) throw new InvalidDataException();
        return ValidateImagePath(Path.GetFullPath(target, Folder), Folder);
    }

    // The folder of a document the user opened, or of an image the user picked, is trusted as is.
    // Only the path below it is checked, so a junction or a cloud folder above it does not block its images.
    private static string ValidateImagePath(string path, string? trusted = null)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))
            throw new InvalidDataException("로컬 이미지 접근 차단");
        var current = path[..3];
        if (trusted is not null && Path.TrimEndingDirectorySeparator(trusted) is { Length: > 3 } folder &&
            path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
            current = folder;
        foreach (var part in path[(current.Length + (current.Length > 3 ? 1 : 0))..].Split('\\'))
        {
            if (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException();
            current = Path.Combine(current, part);
            if (IsRedirection(current)) throw new InvalidDataException("로컬 이미지 접근 차단");
        }
        return path;
    }

    // Symbolic links, junctions and mount points redirect a path. Cloud placeholders such as
    // OneDrive files are reparse points too, but they keep the file where its path says.
    internal static bool IsRedirection(string path)
    {
        if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
        var handle = FindFirstFileW(path, out var data);
        if (handle == -1) return true;
        FindClose(handle);
        const uint NameSurrogate = 0x20000000;
        return (data.Reserved0 & NameSurrogate) != 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public uint CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindFirstFileW(string path, out FindData data);
    [DllImport("kernel32.dll")]
    private static extern bool FindClose(nint handle);

    // A linked page may return to its parent within the folder the user originally opened.
    public (string Path, string? Fragment) ResolveLink(string target, string root)
    {
        string path = ResolveRelative(target, root);
        if (!IsMarkdown(path)) throw new InvalidDataException();
        int hash = target.IndexOf('#');
        return (path, hash < 0 ? null : Uri.UnescapeDataString(target[(hash + 1)..]));
    }

    private string ResolveRelative(string target, string? root)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Length > 4096) throw new InvalidDataException();
        string relative = Uri.UnescapeDataString(target.Split('?', '#')[0]).Replace('/', '\\');
        if (Path.IsPathRooted(relative) || relative.Contains(':')) throw new InvalidDataException();
        string path = Folder;
        foreach (var segment in relative.Split('\\'))
        {
            if (segment == ".") continue;
            if (segment == ".." && root is not null)
            {
                if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                path = Path.GetDirectoryName(path) ?? throw new InvalidDataException();
                continue;
            }
            if (segment is "" or ".." || segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException();
            path = Path.Combine(path, segment);
            if (IsRedirection(path)) throw new InvalidDataException();
        }
        return path;
    }

    public static async Task<ImageData> ReadImageAsync(string path, string? trusted = null)
    {
        string mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".gif" => "image/gif", ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp", ".bmp" => "image/bmp", ".svg" => "image/svg+xml",
            _ => throw new InvalidDataException("지원하지 않는 이미지 형식")
        };
        await using var file = OpenRead(ValidateImagePath(path, trusted));
        if (file.Length > WebImage.Limit) throw new InvalidDataException("이미지 용량 초과 (16 MB)");
        byte[] bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes);
        return WebImage.Decode(bytes, mime);
    }
}
