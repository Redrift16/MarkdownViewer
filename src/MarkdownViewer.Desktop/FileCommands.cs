using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView
{
    private void ConfigureFileCommands()
    {
        // Child controls, including WebView2, may already have handled the routed event.
        Shell.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(DragFile), true);
        Shell.AddHandler(UIElement.DragOverEvent, new DragEventHandler(DragFile), true);
        Shell.AddHandler(UIElement.DropEvent, new DragEventHandler(DropFile), true);
        var recent = new MenuFlyout { Placement = FlyoutPlacementMode.Bottom };
        recent.Opening += (_, _) =>
        {
            SaveReading();
            recent.Items.Clear();
            foreach (var file in history.Read())
            {
                var item = new MenuFlyoutItem { Text = Path.GetFileName(file.Path) + "  ·  " + Path.GetDirectoryName(file.Path) };
                ToolTipService.SetToolTip(item, file.Path);
                item.Click += async (_, _) => await Owner.OpenFileAsync(file.Path);
                recent.Items.Add(item);
            }
            if (recent.Items.Count > 0)
            {
                recent.Items.Add(new MenuFlyoutSeparator());
                var clear = new MenuFlyoutItem { Text = "최근 문서 목록 지우기", Icon = new SymbolIcon(Symbol.Clear) };
                ToolTipService.SetToolTip(clear, "저장된 읽기 위치도 함께 지웁니다. 문서 파일은 유지됩니다.");
                clear.Click += (_, _) =>
                {
                    try
                    {
                        history.Clear();
                        foreach (var view in App.Windows.SelectMany(w => w.Views)) view.ForgetReading();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Warn("최근 문서 목록을 지우지 못했습니다. " + ex.Message);
                    }
                };
                recent.Items.Add(clear);
            }
            else
                recent.Items.Add(new MenuFlyoutItem { Text = "최근에 연 문서가 없습니다.", IsEnabled = false });
        };
        RecentButton.Flyout = recent;

        RefreshRecent();

        var editors = new MenuFlyout { Placement = FlyoutPlacementMode.Bottom };
        foreach (var code in new[] { true, false })
        {
            var name = code ? "Visual Studio Code" : "Zettlr";
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) =>
            {
                if (current is null) return;
                if (Editors.Locate(code) is not { } executable)
                {
                    Warn(name + "의 실행 파일을 기본 설치 폴더에서 찾지 못했습니다.");
                    return;
                }
                if (!File.Exists(current.FullPath)) { Warn("현재 문서가 디스크에 없습니다."); return; }
                try { System.Diagnostics.Process.Start(Editors.StartInfo(executable, current))?.Dispose(); }
                catch (Exception e) { Warn(name + "로 파일을 열지 못했습니다. " + e.Message); }
            };
            editors.Items.Add(item);
        }
        EditButton.Flyout = editors;
    }

    private void RefreshRecent()
    {
        WelcomeRecent.Children.Clear();
        if (current is not null) return;
        foreach (var file in history.Read().Take(3))
        {
            if (WelcomeRecent.Children.Count == 0)
                WelcomeRecent.Children.Add(new TextBlock { Text = "최근 문서", Opacity = .75, Margin = new Thickness(0,0,0,4) });
            var button = new Button
            {
                Content = new TextBlock { Text = Path.GetFileName(file.Path), TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            ToolTipService.SetToolTip(button, file.Path);
            button.Click += async (_, _) => await Owner.OpenFileAsync(file.Path);
            WelcomeRecent.Children.Add(button);
        }
    }

    private void DragFile(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Markdown 문서 열기";
        e.Handled = true;
    }

    private bool OpenDroppedFiles(IReadOnlyList<object>? items)
    {
        var paths = (items ?? []).Select(item => item switch
        {
            StorageFile file => file.Path,
            CoreWebView2File file => file.Path,
            _ => null
        }).OfType<string>().Where(Path.IsPathFullyQualified);
        var files = LaunchFiles.From(paths, null);
        if (files.Paths.Count == 0)
        {
            Warn("Markdown 파일을 놓아 주세요.");
            return false;
        }
        if (!opening) App.Open(files, Owner);
        return true;
    }

    private async void DropFile(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            e.AcceptedOperation = OpenDroppedFiles(items)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
        }
        catch (Exception ex) { Warn("놓은 파일을 열지 못했습니다. " + ex.Message); }
        finally { deferral.Complete(); }
    }
}
