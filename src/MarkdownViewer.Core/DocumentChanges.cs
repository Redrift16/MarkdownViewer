namespace MarkdownViewer.Core;

public sealed class DocumentChanges : IDisposable
{
    private readonly FileSystemWatcher watcher;

    public DocumentChanges(LocalDocument document, Action changed)
    {
        watcher = new FileSystemWatcher(document.Folder, document.Filename)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
        };
        watcher.Changed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Deleted += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.Error += (_, _) => changed();
        watcher.EnableRaisingEvents = true;
    }

    // Editors can truncate in place, hold a lock, or replace the file under its original name.
    public static async Task<LocalDocument> ReadStableAsync(LocalDocument previous, CancellationToken token)
    {
        await Task.Delay(300, token);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var first = await LocalDocument.OpenAsync(previous.FullPath, token);
                if (string.IsNullOrWhiteSpace(first.Markdown) && !string.IsNullOrWhiteSpace(previous.Markdown))
                    throw new InvalidDataException("파일이 비어 있습니다.");
                await Task.Delay(120, token);
                var second = await LocalDocument.OpenAsync(previous.FullPath, token);
                if (!string.Equals(first.Markdown, second.Markdown, StringComparison.Ordinal))
                    throw new IOException("저장 중입니다.");
                return second;
            }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException or InvalidDataException &&
                ex is not DocumentTooLargeException)
            {
                await Task.Delay(120 << attempt, token);
            }
        }
    }

    public void Dispose() => watcher.Dispose();
}
