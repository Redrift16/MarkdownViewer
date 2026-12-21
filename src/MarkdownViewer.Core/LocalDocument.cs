using System.Text;

namespace MarkdownViewer.Core;

public sealed record ImageData(string Mime, string Content);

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
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            var text = await reader.ReadToEndAsync(token);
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
        return ValidateImagePath(Path.GetFullPath(target, Folder));
    }

    private static string ValidateImagePath(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))
            throw new InvalidDataException("로컬 이미지 접근 차단");
        var current = path[..3];
        foreach (var part in path[3..].Split('\\'))
        {
            if (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException();
            current = Path.Combine(current, part);
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("로컬 이미지 접근 차단");
        }
        return path;
    }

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
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        }
        return path;
    }

    public static async Task<ImageData> ReadImageAsync(string path)
    {
        string mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".gif" => "image/gif", ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp", ".bmp" => "image/bmp", ".svg" => "image/svg+xml",
            _ => throw new InvalidDataException("지원하지 않는 이미지 형식")
        };
        await using var file = OpenRead(ValidateImagePath(path));
        if (file.Length > WebImage.Limit) throw new InvalidDataException("이미지 용량 초과 (16 MB)");
        byte[] bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes);
        return WebImage.Decode(bytes, mime);
    }
}
