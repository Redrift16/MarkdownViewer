using System.Text.Json;
using System.Text.Json.Serialization;

namespace MarkdownViewer.Core;

public enum ReadingStyle { A, B, C, D, E, F }
public enum DiagramMode { Auto, Curved, Orthogonal }
public enum ColorMode { System, Light, Dark, Ivory }
public enum WindowBackdrop { None, Mica, MicaAlt, Acrylic }

public sealed record Typography(
    string Font = "sans", string Mono = "JetBrains", int Size = 17, int Code = 15,
    double Leading = 1.8, int Gap = 18, int Width = 800, bool Wrap = false,
    bool Numbers = false, bool FullWidth = false)
{
    public static Typography Default(ReadingStyle style) => style switch
    {
        ReadingStyle.B => new(Size: 18, Gap: 22, Width: 760),
        ReadingStyle.C => new(Font: "serif", Size: 19, Leading: 2, Gap: 20, Width: 660),
        ReadingStyle.D => new(Font: "system", Size: 16, Code: 14, Leading: 1.6, Gap: 16, Width: 920),
        ReadingStyle.E => new(Leading: 1.65, Gap: 12, Width: 940),
        ReadingStyle.F => new(Width: 730, Numbers: true),
        _ => new()
    };

    public const int MinimumWidth = 320;
    public const int MaximumWidth = 2000;

    internal bool Valid => Font is "sans" or "serif" or "system"
        && Mono is "JetBrains" or "Consolas" or "Cascadia Mono"
        && Size is >= 14 and <= 26 && Code is >= 12 and <= 23
        && Leading is >= 1.4 and <= 2.4 && Gap is >= 6 and <= 36 && Width is >= MinimumWidth and <= MaximumWidth;
}

public sealed class Preferences
{
    public ReadingStyle Style { get; set; }
    public ColorMode Theme { get; set; }
    public bool ShowToc { get; set; }
    public bool TocOnRight { get; set; }
    public DiagramMode Diagram { get; set; }
    public bool LocalImages { get; set; } = true;
    public bool WebImages { get; set; } = true;
    public bool AutoLoadWeb { get; set; }
    public bool UseTabs { get; set; } = true;
    public WindowBackdrop Backdrop { get; set; } = WindowBackdrop.Mica;
    // The body shows the backdrop through its theme color only when the window has a backdrop.
    public bool BodyBackdrop { get; set; }
    public int BodyOpacity { get; set; } = 50;
    [JsonIgnore] public bool Translucent => Backdrop != WindowBackdrop.None && BodyBackdrop;
    public Dictionary<ReadingStyle, Typography> Profiles { get; init; } = [];

    [JsonIgnore]
    public Typography Current
    {
        get => Profiles.TryGetValue(Style, out var value) && value is { Valid: true } ? value : Typography.Default(Style);
        set => Profiles[Style] = value;
    }

    public void ResetCurrent() => Profiles.Remove(Style);

    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static Preferences Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path), Format);
            if (settings is { Profiles: not null } && Enum.IsDefined(settings.Style) && Enum.IsDefined(settings.Theme))
            {
                if (!Enum.IsDefined(settings.Backdrop)) settings.Backdrop = WindowBackdrop.Mica;
                if (settings.BodyOpacity is < 0 or > 100) settings.BodyOpacity = 50;
                return settings;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Format));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
