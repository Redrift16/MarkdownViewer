using MarkdownViewer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MarkdownViewer.Desktop;

public sealed partial class MainWindow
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

        var settings = new Flyout();
        settings.Opening += (_, _) => settings.Content = CreateOptions();
        SettingsButton.Flyout = settings;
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

    private ScrollViewer CreateOptions()
    {
        var panel = new StackPanel { Width = 286, Spacing = 12 };
        var scroll = new ScrollViewer { Content = panel, MaxHeight = Math.Max(180,Shell.ActualHeight-150) };
        void TitleText(string value) => panel.Children.Add(new TextBlock { Text = value, FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        void Choice(string label, string[] choices, int selected, Action<int> assign)
        {
            var combo = new ComboBox { Header = label, ItemsSource = choices, SelectedIndex = selected,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { assign(combo.SelectedIndex); Changed(); } };
            panel.Children.Add(combo);
        }
        Slider Range(string label, double value, double min, double max, double step, Action<double> assign)
        {
            var slider = new Slider { Maximum = max, Minimum = min, StepFrequency = step, Value = value };
            AutomationProperties.SetName(slider, label);
            string Caption(double n) => $"{label}    {n:0.##}" + (step < 1 ? "" : " px");
            slider.Header = Caption(value);
            slider.ValueChanged += (_, e) =>
            {
                double n = Math.Round(e.NewValue,2);
                slider.Header = Caption(n);
                assign(n);
                Changed();
            };
            panel.Children.Add(slider);
            return slider;
        }
        void Option(string label, bool value, Action<bool> assign)
        {
            var check = new CheckBox { Content = label, IsChecked = value };
            check.Click += (_, _) => { assign(check.IsChecked == true); Changed(); };
            panel.Children.Add(check);
        }

        TitleText("읽기 설정");
        Choice("색상 테마 · 모든 스타일", ["시스템 설정 따르기", "밝게", "어둡게", "아이보리"],
            (int)preferences.Theme, i => preferences.Theme = (ColorMode)i);
        TitleText(Names[(int)preferences.Style] + " 설정");
        var p = preferences.Current;
        var widthSlider = Range("페이지 너비", p.Width, Typography.MinimumWidth, Typography.MaximumWidth, 10,
            n => preferences.Current = preferences.Current with { Width = (int)n });
        widthSlider.IsEnabled = !p.FullWidth;
        Option("창 너비에 맞춤", p.FullWidth, full =>
        {
            widthSlider.IsEnabled = !full;
            preferences.Current = preferences.Current with { FullWidth = full };
        });
        string[] fonts = ["sans","serif","system"];
        string[] monos = ["JetBrains","Consolas","Cascadia Mono"];
        Choice("본문 글꼴", ["Pretendard","나눔명조","맑은 고딕"], Array.IndexOf(fonts,p.Font),
            i => preferences.Current = preferences.Current with { Font = fonts[i] });
        Choice("코드 글꼴", ["JetBrains Mono","Consolas","Cascadia Mono"], Array.IndexOf(monos,p.Mono),
            i => preferences.Current = preferences.Current with { Mono = monos[i] });
        Range("본문 크기", p.Size,14,26,1, n => preferences.Current = preferences.Current with { Size = (int)n });
        Range("코드 크기", p.Code,12,23,1, n => preferences.Current = preferences.Current with { Code = (int)n });
        Range("줄 높이", p.Leading,1.4,2.4,.05, n => preferences.Current = preferences.Current with { Leading = n });
        Range("문단 간격", p.Gap,6,36,1, n => preferences.Current = preferences.Current with { Gap = (int)n });
        Option("코드 줄바꿈", p.Wrap, v => preferences.Current = preferences.Current with { Wrap = v });
        Option("코드 줄 번호", p.Numbers, v => preferences.Current = preferences.Current with { Numbers = v });
        var reset = new Button { Content = "이 스타일의 기본값 복원", HorizontalAlignment = HorizontalAlignment.Stretch };
        reset.Click += (_, _) => { preferences.ResetCurrent(); Changed(); SettingsButton.Flyout.Hide(); };
        panel.Children.Add(reset);
        return scroll;
    }

    private void ThemeChanged(FrameworkElement sender, object args)
    {
        ApplyCaptionTheme();
        UpdateReader();
    }

    private void ApplyCaptionTheme()
    {
        if (ReaderTitleBar is null) return;
        var caption = AppWindow.TitleBar;
        bool dark = Shell.ActualTheme == ElementTheme.Dark;
        bool system = preferences.Theme == ColorMode.System;
        ReaderTitleBar.Background = system ? null : new SolidColorBrush(dark
            ? Color.FromArgb(255,32,32,32) : Color.FromArgb(255,249,249,249));
        caption.ButtonForegroundColor = system ? null : dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        caption.ButtonInactiveForegroundColor = system ? null : dark ? Microsoft.UI.Colors.LightGray : Microsoft.UI.Colors.DimGray;
    }

    private void ApplyPreferences()
    {
        StyleButton.Content = Names[(int)preferences.Style];
        Shell.RequestedTheme = preferences.Theme switch
        {
            ColorMode.System => ElementTheme.Default,
            ColorMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Light
        };
        ApplyCaptionTheme();
        UpdateReader();
    }

    private void Changed()
    {
        ApplyPreferences();
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void Save()
    {
        saveTimer.Stop();
        try { preferences.Save(settingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn("설정을 저장할 수 없습니다. " + ex.Message);
        }
    }
}
