using System.Text.Json;

namespace Glow;

/// <summary>%APPDATA%\Glow\settings.json. Edit it, then run Glow.exe --reload (most things are in the tray too).</summary>
internal sealed class Settings
{
    /// <summary>Glow on or off.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Press to open the search pill. "Off" turns the key off.</summary>
    public string Key { get; set; } = "Ctrl+Alt+F";
    /// <summary>Tab / Enter also moves the mouse onto the match it steps to.</summary>
    public bool MoveCursor { get; set; } = true;
    /// <summary>How often the screens are read again while Glow is open (ms); unchanged screens are skipped.</summary>
    public int RefreshMs { get; set; } = 1500;
    /// <summary>Letters needed before anything glows.</summary>
    public int MinLength { get; set; } = 2;
    /// <summary>For screenshots of Glow itself: let screen captures see its windows. Off normally, so Glow never reads its own pill.</summary>
    public bool ShowInCaptures { get; set; } = false;
    /// <summary>The first-run hello has been shown.</summary>
    public bool Welcomed { get; set; }

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glow");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Current { get; private set; } = Load();

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Clean(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new());
        }
        catch (Exception ex) { Log.Write($"settings unreadable, using defaults: {ex.Message}"); }
        var fresh = new Settings();
        Save(fresh);
        return fresh;
    }

    public static void Reload() => Current = Load();

    public static void Save(Settings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Opts));
        }
        catch (Exception ex) { Log.Write($"couldn't save settings: {ex.Message}"); }
    }

    static Settings Clean(Settings s)
    {
        s.RefreshMs = Math.Clamp(s.RefreshMs, 500, 10000);
        s.MinLength = Math.Clamp(s.MinLength, 1, 10);
        if (string.IsNullOrWhiteSpace(s.Key)) s.Key = "Ctrl+Alt+F";
        return s;
    }
}

/// <summary>glow.log: start, key, timings and counts only. Never what was typed or read off the screen.</summary>
internal static class Log
{
    static readonly object Gate = new();

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Settings.Dir);
                var path = Path.Combine(Settings.Dir, "glow.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512_000) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
