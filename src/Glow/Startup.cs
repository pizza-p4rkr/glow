using Microsoft.Win32;

namespace Glow;

/// <summary>
/// "Start with Windows": one value under HKCU\...\Run (this user only, no admin needed). The registry is
/// the only record of it, so it can't drift from what Windows actually does.
/// </summary>
internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "Glow";

    static string Command => $"\"{Environment.ProcessPath}\" --startup";

    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(Name) is string;
            }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(Name, Command);
            else key.DeleteValue(Name, throwOnMissingValue: false);
            Log.Write($"start with Windows: {(on ? "on" : "off")}");
        }
        catch (Exception ex) { Log.Write($"start with Windows: {ex.Message}"); }
    }

    /// <summary>If it's switched on but points at an old copy (the exe was moved or updated), point it here.</summary>
    public static void Repair()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(Name) is string current && !string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(Name, Command);
                Log.Write("start with Windows: now points at this copy");
            }
        }
        catch (Exception ex) { Log.Write($"start with Windows: {ex.Message}"); }
    }
}
