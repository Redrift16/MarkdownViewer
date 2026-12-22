using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MarkdownViewer.Desktop;

public sealed partial class DocumentView
{
    private static readonly string[] Names = ["대화창", "개발 블로그", "전자책", "GitHub 문서", "Notion 문서", "개발자 학습"];
    private static readonly string[] Descriptions = [
        "한 단으로 차분하게 읽기", "큰 제목과 진행 표시", "명조와 여유 있는 행간",
        "파일 구조와 선명한 표", "넓은 본문과 작은 여백", "어두운 코드와 줄 번호"
    ];

    private void ConfigureMenus()
    {
        var menu = new Flyout();
        var items = new StackPanel { Spacing = 3 };
        foreach (ReadingStyle style in Enum.GetValues<ReadingStyle>())
        {
            int i = (int)style;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            row.Children.Add(Preview(style));
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = Names[i], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            label.Children.Add(new TextBlock { Text = Descriptions[i], FontSize = 12, Opacity = .72 });
            row.Children.Add(label);
            var button = new Button { Content = row, Width = 262, Padding = new Thickness(10, 7, 10, 7),
                HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(button, Names[i]);
            button.Click += (_, _) =>
            {
                menu.Hide();
                preferences.Style = style;
                Changed();
            };
            items.Children.Add(button);
        }
        menu.Content = items;
        menu.Opening += (_, _) =>
        {
            for (var i=0; i<items.Children.Count; i++)
                ((Button)items.Children[i]).Style = (Style)Application.Current.Resources[
                    i == (int)preferences.Style ? "AccentButtonStyle" : "DefaultButtonStyle"];
        };
        StyleButton.Flyout = menu;
    }

    private static FrameworkElement Preview(ReadingStyle style)
    {
        static SolidColorBrush Brush(byte r, byte g, byte b) => new(Color.FromArgb(255,r,g,b));
        var paper = new Canvas { Width = 62, Height = 40, Background = style == ReadingStyle.C ?
            Brush(252,242,218) : Brush(242,245,248) };
        void Line(int x, int y, int width, int height, Brush brush)
        {
            var shape = new Border { Width=width, Height=height, Background=brush, CornerRadius=new CornerRadius(1) };
            Canvas.SetLeft(shape,x);
            Canvas.SetTop(shape,y);
            paper.Children.Add(shape);
        }
        var text = Brush(147,163,178);
        var ink = Brush(59,77,93);
        int x = style switch { ReadingStyle.D=>18, ReadingStyle.C=>14, ReadingStyle.A=>10, ReadingStyle.F=>12, _=>5 };
        int width = style switch { ReadingStyle.D=>39, ReadingStyle.C=>34, ReadingStyle.B=>36, ReadingStyle.F=>38, _=>57-x };
        Line(style==ReadingStyle.C ? 21 : x, 6, width/2, style==ReadingStyle.B ? 5 : 3, ink);
        Line(x,14,width,2,text);
        Line(x,19,width-7,2,text);
        if (style==ReadingStyle.D || style==ReadingStyle.B)
            for (int i=0; i<6; i++) Line(style==ReadingStyle.D ? 4 : 46,6+i*5,10,2,text);
        if (style==ReadingStyle.F) Line(5,25,52,11,ink);
        else if (style==ReadingStyle.A) Line(x,25,width,10,Brush(157,212,198));
        else
        {
            Line(x,26,width,2,text);
            Line(x,31,width-10,2,text);
        }
        return paper;
    }

    // Open under the button like any button flyout. A button moved into the overflow popup
    // disappears with that popup, so then the toolbar is the anchor (42).
    private void SettingsClicked(object sender, RoutedEventArgs e)
        => ShowSettings(SettingsButton.IsInOverflow ? Tools : SettingsButton);

    private void ShowSettings(FrameworkElement anchor)
    {
        Tools.IsOpen = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || !IsLoaded || Owner.Selected != this) return;
            settings.ShowAt(anchor);
        });
    }

    private void TabsClicked(object sender, RoutedEventArgs e) => SetTabs(!preferences.UseTabs);

    private void SetTabs(bool enabled)
    {
        Tools.IsOpen = false;
        preferences.UseTabs = enabled;
        Changed();
        Owner.Activate();
    }

    private static readonly string[] Fonts = ["sans", "serif", "system"];
    private static readonly string[] Monos = ["JetBrains", "Consolas", "Cascadia Mono"];
    private bool loadingOptions = true; // Slider ranges in XAML raise ValueChanged during InitializeComponent.

    // The layout lives in DocumentView.xaml. Here the controls only take the saved values and write them back.
    private void SettingsOpening(object sender, object args)
    {
        loadingOptions = true;
        try
        {
            Options.Width = Math.Clamp(Shell.ActualWidth - 76, 168, 300);
            ThemeChoice.SelectedIndex = (int)preferences.Theme;
            TocChoice.SelectedIndex = preferences.TocOnRight ? 1 : 0;
            BackdropChoice.SelectedIndex = (int)preferences.Backdrop;
            BodyBackdropOption.IsChecked = preferences.BodyBackdrop;
            OpacitySlider.Value = preferences.BodyOpacity;
            DiagramChoice.SelectedIndex = (int)preferences.Diagram;
            LocalImagesOption.IsChecked = preferences.LocalImages;
            WebImagesOption.IsChecked = preferences.WebImages;
            AutoLoadOption.IsChecked = preferences.AutoLoadWeb;
            ToolTipService.SetToolTip(ResetButton,
                $"{Names[(int)preferences.Style]} 스타일의 페이지·본문·코드 설정만 기본값으로 되돌립니다.");
            var p = preferences.Current;
            WidthSlider.Minimum = Typography.MinimumWidth;
            WidthSlider.Maximum = Typography.MaximumWidth;
            WidthSlider.Value = p.Width;
            FullWidthOption.IsChecked = p.FullWidth;
            FontChoice.SelectedIndex = Array.IndexOf(Fonts, p.Font);
            SizeSlider.Value = p.Size;
            LeadingSlider.Value = p.Leading;
            GapSlider.Value = p.Gap;
            MonoChoice.SelectedIndex = Array.IndexOf(Monos, p.Mono);
            CodeSlider.Value = p.Code;
            WrapOption.IsChecked = p.Wrap;
            NumbersOption.IsChecked = p.Numbers;
            UpdateOptionLabels();
        }
        finally { loadingOptions = false; }
    }

    private void UpdateOptionLabels()
    {
        WidthSlider.IsEnabled = FullWidthOption.IsChecked != true;
        // Without a window backdrop there is nothing to show through the body (46).
        bool backdrop = BackdropChoice.SelectedIndex > (int)WindowBackdrop.None;
        BodyBackdropOption.Visibility = backdrop ? Visibility.Visible : Visibility.Collapsed;
        OpacitySlider.Visibility = backdrop && BodyBackdropOption.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        foreach (var slider in new[] { OpacitySlider, WidthSlider, SizeSlider, LeadingSlider, GapSlider, CodeSlider })
            slider.Header = $"{AutomationProperties.GetName(slider)}    {Math.Round(slider.Value, 2):0.##}" +
                (slider == OpacitySlider ? "%" : slider.StepFrequency < 1 ? "" : " px");
    }

    private void OptionChanged(object sender, object args)
    {
        if (loadingOptions) return;
        UpdateOptionLabels();
        if (ThemeChoice.SelectedIndex < 0 || TocChoice.SelectedIndex < 0 || DiagramChoice.SelectedIndex < 0 ||
            FontChoice.SelectedIndex < 0 || MonoChoice.SelectedIndex < 0 || BackdropChoice.SelectedIndex < 0) return;
        preferences.Theme = (ColorMode)ThemeChoice.SelectedIndex;
        preferences.TocOnRight = TocChoice.SelectedIndex == 1;
        preferences.Backdrop = (WindowBackdrop)BackdropChoice.SelectedIndex;
        preferences.BodyBackdrop = BodyBackdropOption.IsChecked == true;
        preferences.BodyOpacity = (int)Math.Round(OpacitySlider.Value);
        preferences.Diagram = (DiagramMode)DiagramChoice.SelectedIndex;
        preferences.LocalImages = LocalImagesOption.IsChecked == true;
        preferences.WebImages = WebImagesOption.IsChecked == true;
        preferences.AutoLoadWeb = AutoLoadOption.IsChecked == true;
        preferences.Current = preferences.Current with
        {
            Width = (int)WidthSlider.Value, FullWidth = FullWidthOption.IsChecked == true,
            Font = Fonts[FontChoice.SelectedIndex], Size = (int)SizeSlider.Value,
            Leading = Math.Round(LeadingSlider.Value, 2), Gap = (int)GapSlider.Value,
            Mono = Monos[MonoChoice.SelectedIndex], Code = (int)CodeSlider.Value,
            Wrap = WrapOption.IsChecked == true, Numbers = NumbersOption.IsChecked == true
        };
        Changed();
    }

    private void ResetClicked(object sender, RoutedEventArgs args)
    {
        preferences.ResetCurrent();
        Changed();
        settings.Hide();
    }

    internal void ApplyPreferences()
    {
        StyleButton.Content = Names[(int)preferences.Style];
        if (imageOptions != (preferences.LocalImages, preferences.WebImages, preferences.AutoLoadWeb))
        {
            ResetImages();
            imageOptions = (preferences.LocalImages, preferences.WebImages, preferences.AutoLoadWeb);
        }
        TabsButton.Label = TabsLabel;
        MoveButton.Visibility = preferences.UseTabs ? Visibility.Visible : Visibility.Collapsed;
        UpdateSurfaces();
        UpdateReader();
    }

    // With the body backdrop on, the page color is drawn by the reader at the chosen opacity, and the
    // toolbar and start screen use the same opacity. The page layer stays only where no document shows.
    // Without it WebView2 shows this color until the page has its first settings, so it matches --bg of the
    // theme in reader.css instead of the white default (47).
    private Color PageColor => preferences.Translucent ? Microsoft.UI.Colors.Transparent : ReaderTheme switch
    {
        "dark" => Color.FromArgb(255, 0x19, 0x1c, 0x22),
        "ivory" => Color.FromArgb(255, 0xfa, 0xf5, 0xe9),
        _ => Microsoft.UI.Colors.White
    };

    private void UpdateSurfaces()
    {
        double alpha = preferences.Translucent ? preferences.BodyOpacity / 100.0 : 1;
        bool blank = Welcome.Visibility == Visibility.Visible || Parked.Visibility == Visibility.Visible;
        ToolsBackground.Opacity = alpha;
        PageBackground.Opacity = blank || !preferences.Translucent ? alpha : 0;
        // The start screen covers an empty reader page, which would otherwise show through it. Until the reader
        // has loaded, WebView2 would show the window backdrop instead of the page color below it (47).
        BrowserHost.Opacity = Welcome.Visibility == Visibility.Visible || !ready ? 0 : 1;
        if (Browser is not null && Browser.DefaultBackgroundColor != PageColor) Browser.DefaultBackgroundColor = PageColor;
    }

    private static void Changed() => App.ChangeSettings();
}
