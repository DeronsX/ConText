using System.Text.Json;

namespace ConText;

public sealed class Look
{
    public Look Snapshot()
    {
        var copy = (Look)MemberwiseClone();
        copy.Colors = new(Colors);
        return copy;
    }
    public string Mode { get; set; } = "Тёмная";
    public Dictionary<string, string> Colors { get; set; } = [];
    public string Font { get; set; } = "Inter";
    public double Size { get; set; } = 15;
    public int Weight { get; set; } = 600;
    public int Typography { get; set; }
    public double Radius { get; set; } = 9;
    public double Density { get; set; } = 1;
    // Only 1.0.0–1.0.1 wrote this setting. Do not migrate a later explicit choice twice.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Motion { get; set; }
}
public sealed class Preferences
{
    public Dictionary<string,Look> Themes { get; set; } = [];
    public Look Look { get; set; } = new();
    public bool StartHidden { get; set; }
    public bool AutoStart { get; set; }
    public bool ToTray { get; set; } = true;
    public bool Hook { get; set; } = true;
    public bool Sounds { get; set; } = true;
    public int PrefixDelay { get; set; } = 120;
    public bool AdaptivePrefix { get; set; } = true;
    internal int ContinuationDelay(double gapMs)
    {
        // Only called when a real longer shortcut exists. Avoid taking an
        // inter-word pause as the cadence of the current abbreviation.
        if (!AdaptivePrefix || gapMs <= 0 || gapMs > 650) return PrefixDelay;
        return Math.Max(PrefixDelay, Math.Min(400, (int)Math.Ceiling(gapMs * 1.5 + 20)));
    }
    public int Volume { get; set; } = 20;
    public int PostReadDelay { get; set; }
    // Migrate the old 320 ms default once. Preserve deliberate compatibility delays.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? RestoreDelay { get; set; }
    public string SearchKey { get; set; } = "Ctrl+Shift+Space";
    public string PauseKey { get; set; } = "Ctrl+Shift+F12";
    public string Exclusions { get; set; } = "";
    public string Games { get; set; } = "";
    public string Profiles { get; set; } = "";
    public int Keep { get; set; } = 12;
    public int BackupHours { get; set; } = 24;
    public string BackupFolder { get; set; } = "";
    public string View { get; set; } = "Все разделы";
    public string Sort { get; set; } = "Порядок";
    public string Format { get; set; } = "context";
    public MenuPosition MenuPosition { get; set; }
    public bool Classic { get; set; }
    public HashSet<Guid> Expanded { get; set; } = [];
    public bool AllSearch { get; set; }
    public Paste Method { get; set; }
    public bool AnyLayout { get; set; }
    public bool Exact { get; set; } = true; // Retained for old settings files only.
    public bool Boundary { get; set; } = true; // Only for round-tripping older settings.
    public Trigger Trigger { get; set; }
    public double W { get; set; } = 1240;
    public double H { get; set; } = 804;
    public double X { get; set; } = -10000;
    public double Y { get; set; }
    public bool Max { get; set; }
    public double Ratio { get; set; } = .39;
    public Dictionary<string, Guid> Last { get; set; } = [];
    public Dictionary<string, double> Scroll { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    public static Preferences Read(string path)
    {
        var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();
        if (p.Expanded == null || p.Look?.Colors == null || p.Recent == null || p.Last == null || p.Scroll == null || p.View == null ||
            p.Exclusions == null || p.SearchKey == null || p.PauseKey == null || p.Profiles == null || p.Games == null ||
            p.BackupFolder == null || !Enum.IsDefined(p.Trigger) || !Enum.IsDefined(p.Method)) throw new InvalidDataException();
        if (!Enum.IsDefined(p.MenuPosition)) p.MenuPosition = MenuPosition.Caret;
        p.Themes ??= [];
        if (p.Themes.Any(x=>string.IsNullOrWhiteSpace(x.Key) || x.Value?.Colors == null || x.Value.Font == null))
            throw new InvalidDataException("Не удалось прочитать сохранённую тему.");
        if (p.Look is { Motion: not null, Font: "Manrope", Size: 14, Weight: 500 })
        {
            p.Look.Font = "Inter";
            p.Look.Size = 15;
        }
        if (p.Look is { Typography: 0, Font: "Inter", Size: 15, Weight: 500 }) p.Look.Weight = 600;
        p.Look.Typography = 1;
        p.Look.Motion = null;
        p.PrefixDelay = Math.Clamp(p.PrefixDelay, 60, 500);
        if (p.RestoreDelay is int legacy && legacy != 320) p.PostReadDelay = legacy;
        p.RestoreDelay = null;
        p.PostReadDelay = Math.Clamp(p.PostReadDelay, 0, 5000);
        p.BackupHours = Math.Clamp(p.BackupHours, 0, 8760);
        p.Ratio = Math.Clamp(p.Ratio, .2, .7); p.Volume = Math.Clamp(p.Volume, 0, 100); return p;
    }
}
public static class Paths
{
    public static bool Portable => !File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.flag"));
    public static string Root => Lab.Root ?? (Portable ? AppContext.BaseDirectory : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ConText", "UserData"));
    public static string FileIn(string dir, string name = "")
    {
        var d = Path.Combine(Root, dir); Directory.CreateDirectory(d); return Path.Combine(d, name);
    }
    public static string Config => FileIn("config", "settings.json");
}
