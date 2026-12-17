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
    [JsonPropertyName("last_boost_preset")] public string LastBoostPreset { get; set; } = "max";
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
    [JsonPropertyName("hotkeys_enabled")] public bool HotkeysEnabled { get; set; } = true;
    [JsonPropertyName("osd_enabled")] public bool OsdEnabled { get; set; } = true;
    [JsonPropertyName("sensor_source")] public string SensorSource { get; set; } = "precise";
    [JsonPropertyName("check_updates")] public bool CheckUpdates { get; set; } = true;
    [JsonPropertyName("last_update_check")] public string LastUpdateCheck { get; set; } = "";

    [JsonIgnore] public ObservableCollection<HistoryEntry> EventItems { get; } = new();

    public void Normalize()
    {
        if (ThemeMode is not ("light" or "dark" or "system")) ThemeMode = "light";
        if (LastPreset is not ("eco" or "balance" or "max")) LastPreset = "balance";
        if (LastBoostPreset is not ("balance" or "max")) LastBoostPreset = "max";
        if (AutoAcProfile is not ("eco" or "balance" or "max")) AutoAcProfile = "max";
        if (AutoDcProfile is not ("eco" or "balance" or "max")) AutoDcProfile = "eco";
        if (SensorSource is not ("precise" or "acpi")) SensorSource = "precise";
        if (!double.IsFinite(ThermalLimit) || ThermalLimit is < 60 or > 105) ThermalLimit = 85;
        GamePath ??= "";
        LastUpdateCheck ??= "";
        Backup ??= new Dictionary<string, PowerSnapshot>();
        ThermalOverrides ??= new Dictionary<string, PowerSnapshot>();
        History ??= new List<HistoryEntry>();
        History.RemoveAll(entry => entry is null);
        foreach (var entry in History)
            if (entry.ColorKey is not ("green" or "red" or "yellow" or "blue")) entry.ColorKey = "blue";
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

    /// <summary>Сообщение для пользователя, если файл настроек был повреждён.</summary>
    public string? LoadWarning { get; private set; }

    /// <summary>Текст последней ошибки записи настроек (null, если запись прошла успешно).</summary>
    public string? LastSaveError { get; private set; }

    public AppSettings Load()
    {
        string? json = null;
        try
        {
            if (File.Exists(FilePath))
            {
                json = File.ReadAllText(FilePath);
                var value = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (value is not null)
                {
                    value.Normalize();
                    return value;
                }
            }
        }
        catch (Exception error)
        {
            // Не теряем файл молча: сохраняем копию повреждённых настроек рядом с оригиналом.
            var backupName = $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            try
            {
                File.Copy(FilePath, Path.Combine(Path.GetDirectoryName(FilePath)!, backupName), true);
                LoadWarning = $"Файл настроек повреждён и сброшен. Копия сохранена как {backupName}.";
            }
            catch
            {
                LoadWarning = "Файл настроек повреждён и сброшен к значениям по умолчанию.";
            }
            App.WriteCrashLog("Settings", error);
        }

        var settings = new AppSettings();
        if (json is not null) Salvage(json, settings);
        settings.Normalize();
        return settings;
    }

    /// <summary>
    /// Пытается достать из повреждённого файла самое важное: исходные значения Windows
    /// и незавершённые температурные/игровые переопределения.
    /// </summary>
    private static void Salvage(string json, AppSettings target)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch { return; }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("backup", out var backup))
                try { target.Backup = backup.Deserialize<Dictionary<string, PowerSnapshot>>(JsonOptions) ?? new(); } catch { }
            if (root.TryGetProperty("thermal_overrides", out var thermal))
                try { target.ThermalOverrides = thermal.Deserialize<Dictionary<string, PowerSnapshot>>(JsonOptions) ?? new(); } catch { }
            if (root.TryGetProperty("game_override", out var game))
                try { target.GameOverride = game.Deserialize<GameSnapshot>(JsonOptions); } catch { }
        }
    }

    public bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporary, FilePath, true);
            LastSaveError = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LastSaveError = error.Message;
            App.WriteCrashLog("Settings save", error);
            return false;
        }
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
    [JsonPropertyName("color")] public string ColorKey { get; set; } = "blue";
    [JsonIgnore] public Brush Brush => ColorKey switch
    {
        "green" => new SolidColorBrush(Color.FromRgb(22, 136, 76)),
        "red" => new SolidColorBrush(Color.FromRgb(198, 53, 62)),
        "yellow" => new SolidColorBrush(Color.FromRgb(198, 121, 18)),
        _ => new SolidColorBrush(Color.FromRgb(8, 120, 232)),
    };
}

internal sealed record PowerScheme(string Guid, string Name);
internal sealed record CpuTelemetry(double? Load, double? FrequencyMhz, double? TemperatureC, bool? OnAc, string? TemperatureSource = null);
