using System.IO;
using System.Text.Json;

namespace OOTRemakeTrainer.Services;

public sealed class HotkeyBinding
{
    public uint Modifiers { get; set; }   // MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4
    public uint Key { get; set; }         // virtual-key code
}

public sealed class AppSettings
{
    /// <summary>Hotkeys by feature kind ("god", "ammo"…): one key acts on that feature in the content being played.</summary>
    public Dictionary<string, HotkeyBinding> Hotkeys { get; set; } = new();
    public Dictionary<string, bool> Enabled { get; set; } = new();
    public bool RestoreTogglesOnStart { get; set; } = true;
    public Dictionary<string, double> Values { get; set; } = new();
    /// <summary>Show the tab of the content detected in the game automatically.</summary>
    public bool FollowGameMode { get; set; } = true;
    public string SelectedTab { get; set; } = "";
    public string UpdateManifestUrl { get; set; } = UpdateDefaults.ManifestUrl;
    public bool CheckUpdatesOnStart { get; set; } = true;
    public string PendingUpdateVersion { get; set; } = "";
    public List<string> SkippedUpdateVersions { get; set; } = new();
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = double.NaN;
    public double WindowHeight { get; set; } = double.NaN;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OOTRemakeTrainer");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) { var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings(); if (string.IsNullOrWhiteSpace(s.UpdateManifestUrl)) s.UpdateManifestUrl = UpdateDefaults.ManifestUrl; return s; }
        }
        catch { /* corrupted file → defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}

public static class UpdateDefaults
{
    /// <summary>Default update channel (signed manifest of the latest release).</summary>
    public const string ManifestUrl = "https://github.com/JbOfficiel/OOTRemakeTrainer/releases/latest/download/update.json";
}
