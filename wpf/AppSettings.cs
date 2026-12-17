using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace CPUBoostSwitch;

internal sealed class AppSettings
{
    [JsonPropertyName("themeMode")] public string ThemeMode { get; set; } = "light";
    [JsonPropertyName("useWindowsAccent")] public bool UseWindowsAccent { get; set; }
    [JsonPropertyName("backup")] public Dictionary<string, PowerSnapshot> Backup { get; set; } = new();
    [JsonPropertyName("history")] public List<HistoryEntry> History { get; set; } = new();
    [JsonPropertyName("last_preset")] public string LastPreset { get; set; } = "balance";
    [JsonPropertyName("auto_power")] public bool AutoPower { get; set; }
    [JsonPropertyName("thermal_enabled")] public bool ThermalEnabled { get; set; }
    [JsonPropertyName("thermal_limit")] public double ThermalLimit { get; set; } = 85;
    [JsonPropertyName("thermal_overrides")] public Dictionary<string, PowerSnapshot> ThermalOverrides { get; set; } = new();
    [JsonPropertyName("apply_startup")] public bool ApplyStartup { get; set; }
    [JsonPropertyName("start_minimized")] public bool StartMinimized { get; set; }
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;
    [JsonPropertyName("notifications")] public bool Notifications { get; set; } = true;
    [JsonPropertyName("auto_ac_profile")] public string AutoAcProfile { get; set; } = "max";
    [JsonPropertyName("auto_dc_profile")] public string AutoDcProfile { get; set; } = "eco";
    [JsonPropertyName("game_enabled")] public bool GameEnabled { get; set; }
    [JsonPropertyName("game_path")] public string GamePath { get; set; } = "";
    [JsonPropertyName("game_override")] public GameSnapshot? GameOverride { get; set; }

    [JsonIgnore] public ObservableCollection<HistoryEntry> EventItems { get; } = new();

    public void Normalize()
    {
        if (ThemeMode is not ("light" or "dark" or "system")) ThemeMode = "light";
        if (LastPreset is not ("eco" or "balance" or "max")) LastPreset = "balance";
        if (AutoAcProfile is not ("eco" or "balance" or "max")) AutoAcProfile = "max";
        if (AutoDcProfile is not ("eco" or "balance" or "max")) AutoDcProfile = "eco";
        if (!double.IsFinite(ThermalLimit) || ThermalLimit is < 60 or > 105) ThermalLimit = 85;
        Backup ??= new Dictionary<string, PowerSnapshot>();
        ThermalOverrides ??= new Dictionary<string, PowerSnapshot>();
        History ??= new List<HistoryEntry>();
        EventItems.Clear();
        foreach (var entry in History.TakeLast(100).Reverse()) EventItems.Add(entry);
    }

    public void AddEvent(string text, string color = "blue")
    {
        var entry = new HistoryEntry { Time = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"), Text = text, ColorKey = color };
        History.Add(entry);
        if (History.Count > 100) History.RemoveAt(0);
        EventItems.Insert(0, entry);
        while (EventItems.Count > 100) EventItems.RemoveAt(EventItems.Count - 1);
    }
}

internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CPUBoostSwitch", "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var value = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (value is not null)
                {
                    value.Normalize();
                    return value;
                }
            }
        }
        catch { }
        var settings = new AppSettings();
        settings.Normalize();
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, FilePath, true);
    }
}

internal class PowerSnapshot
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("ac")] public int Ac { get; set; }
    [JsonPropertyName("dc")] public int Dc { get; set; }
    [JsonPropertyName("saved_at")] public string SavedAt { get; set; } = "";
}

internal sealed class GameSnapshot : PowerSnapshot
{
    [JsonPropertyName("scheme")] public string Scheme { get; set; } = "";
}

internal sealed class HistoryEntry
{
    [JsonPropertyName("time")] public string Time { get; set; } = "--:--";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonIgnore] public string ColorKey { get; set; } = "blue";
    [JsonIgnore] public Brush Brush => ColorKey switch
    {
        "green" => new SolidColorBrush(Color.FromRgb(22, 136, 76)),
        "red" => new SolidColorBrush(Color.FromRgb(198, 53, 62)),
        "yellow" => new SolidColorBrush(Color.FromRgb(198, 121, 18)),
        _ => new SolidColorBrush(Color.FromRgb(8, 120, 232)),
    };
}

internal sealed record PowerScheme(string Guid, string Name);
internal sealed record CpuTelemetry(double? Load, double? FrequencyMhz, double? TemperatureC, bool? OnAc);
