using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace CPUBoostSwitch;

internal sealed class AppSettings
{
    internal AppSettings WithGameOverride(GameSnapshot? snapshot)
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.GameOverride = snapshot;
        return copy;
    }

    /// <summary>Процессы, которые не включают «Максимум» в полноэкранном режиме: браузеры, плееры, презентации.</summary>
    public static readonly string[] DefaultFullscreenExclusions =
    {
        "chrome", "msedge", "firefox", "opera", "brave", "browser", "yandex", "vivaldi",
        "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be64", "potplayermini64", "wmplayer",
        "video.ui", "microsoft.media.player", "powerpnt", "explorer", "applicationframehost",
    };

    /// <summary>Режимы PERFBOOSTMODE, которые можно назначить отдельной игре.</summary>
    public static readonly int[] AllowedGameBoostModes = { 2, 4, 5 };

    /// <summary>
    /// Горячие клавиши по умолчанию. Пустая строка в настройках — действие без горячей клавиши.
    /// «По кругу» (cycle) по умолчанию не назначена, чтобы не занимать сочетание без спроса.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultHotkeys = new Dictionary<string, string>
    {
        ["eco"] = "Ctrl+Alt+1",
        ["balance"] = "Ctrl+Alt+2",
        ["max"] = "Ctrl+Alt+3",
        ["toggle"] = "Ctrl+Alt+B",
        ["cycle"] = "",
    };

    [JsonPropertyName("language")] public string Language { get; set; } = Loc.Auto;
    [JsonPropertyName("themeMode")] public string ThemeMode { get; set; } = "light";
    [JsonPropertyName("useWindowsAccent")] public bool UseWindowsAccent { get; set; }
    [JsonPropertyName("backup")] public Dictionary<string, PowerSnapshot> Backup { get; set; } = new();
    [JsonPropertyName("history")] public List<HistoryEntry> History { get; set; } = new();
    [JsonPropertyName("last_preset")] public string LastPreset { get; set; } = "balance";
    [JsonPropertyName("last_boost_preset")] public string LastBoostPreset { get; set; } = "max";
    // Режим PERFBOOSTMODE (0–6) для каждого профиля. Значения по умолчанию совпадают с 3.2,
    // поэтому после обновления профили работают так же, пока пользователь их не изменит.
    [JsonPropertyName("boost_eco_ac")] public int BoostEcoAc { get; set; } = 0;
    [JsonPropertyName("boost_eco_dc")] public int BoostEcoDc { get; set; } = 0;
    [JsonPropertyName("boost_balance_ac")] public int BoostBalanceAc { get; set; } = 2;
    [JsonPropertyName("boost_balance_dc")] public int BoostBalanceDc { get; set; } = 0;
    [JsonPropertyName("boost_max_ac")] public int BoostMaxAc { get; set; } = 2;
    [JsonPropertyName("boost_max_dc")] public int BoostMaxDc { get; set; } = 2;
    [JsonPropertyName("auto_power")] public bool AutoPower { get; set; }
    [JsonPropertyName("thermal_enabled")] public bool ThermalEnabled { get; set; }
    [JsonPropertyName("thermal_limit")] public double ThermalLimit { get; set; } = 85;
    /// <summary>Порог возврата Boost после остывания (гистерезис). 0 — ещё не задан, берётся порог − 10 °C.</summary>
    [JsonPropertyName("thermal_restore")] public double ThermalRestore { get; set; }
    [JsonPropertyName("thermal_overrides")] public Dictionary<string, PowerSnapshot> ThermalOverrides { get; set; } = new();
    [JsonPropertyName("apply_startup")] public bool ApplyStartup { get; set; }
    [JsonPropertyName("start_minimized")] public bool StartMinimized { get; set; }
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;
    [JsonPropertyName("notifications")] public bool Notifications { get; set; } = true;
    [JsonPropertyName("auto_ac_profile")] public string AutoAcProfile { get; set; } = "max";
    [JsonPropertyName("auto_dc_profile")] public string AutoDcProfile { get; set; } = "eco";
    [JsonPropertyName("game_enabled")] public bool GameEnabled { get; set; }
    [JsonPropertyName("game_paths")] public List<string> GamePaths { get; set; } = new();
    /// <summary>Собственный режим Boost игры (путь → 2, 4 или 5). Нет записи — профиль «Максимум».</summary>
    [JsonPropertyName("game_boost_modes")] public Dictionary<string, int> GameBoostModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Устаревшее поле 3.1 (одна игра). Переносится в GamePaths и больше не сохраняется.</summary>
    [JsonPropertyName("game_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GamePath { get; set; }
    [JsonPropertyName("game_override")] public GameSnapshot? GameOverride { get; set; }
    [JsonPropertyName("fullscreen_auto")] public bool FullscreenAuto { get; set; }
    [JsonPropertyName("fullscreen_exclusions")] public List<string> FullscreenExclusions { get; set; } = new(DefaultFullscreenExclusions);
    [JsonPropertyName("return_delay")] public int ReturnDelaySeconds { get; set; } = 5;
    [JsonPropertyName("eco_max_state_ac")] public int EcoMaxStateAc { get; set; } = 100;
    [JsonPropertyName("eco_max_state_dc")] public int EcoMaxStateDc { get; set; } = 100;
    [JsonPropertyName("cooling_eco")] public string CoolingEco { get; set; } = "keep";
    [JsonPropertyName("cooling_balance")] public string CoolingBalance { get; set; } = "keep";
    [JsonPropertyName("cooling_max")] public string CoolingMax { get; set; } = "keep";
    [JsonPropertyName("hotkeys_enabled")] public bool HotkeysEnabled { get; set; } = true;
    [JsonPropertyName("hotkeys")] public Dictionary<string, string> Hotkeys { get; set; } = new(DefaultHotkeys);
    [JsonPropertyName("osd_enabled")] public bool OsdEnabled { get; set; } = true;
    [JsonPropertyName("osd_corner")] public string OsdCorner { get; set; } = "bottom-right";
    [JsonPropertyName("osd_duration")] public double OsdDuration { get; set; } = 1.5;
    [JsonPropertyName("sensor_source")] public string SensorSource { get; set; } = "precise";
    [JsonPropertyName("check_updates")] public bool CheckUpdates { get; set; } = true;
    [JsonPropertyName("last_update_check")] public string LastUpdateCheck { get; set; } = "";

    [JsonIgnore] public ObservableCollection<HistoryEntry> EventItems { get; } = new();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Language) || (Language != Loc.Auto && !Loc.IsAvailable(Language))) Language = Loc.Auto;
        if (ThemeMode is not ("light" or "dark" or "system")) ThemeMode = "light";
        if (LastPreset is not ("eco" or "balance" or "max")) LastPreset = "balance";
        if (LastBoostPreset is not ("balance" or "max")) LastBoostPreset = "max";
        if (AutoAcProfile is not ("eco" or "balance" or "max")) AutoAcProfile = "max";
        if (AutoDcProfile is not ("eco" or "balance" or "max")) AutoDcProfile = "eco";
        if (SensorSource is not ("precise" or "acpi")) SensorSource = "precise";
        if (OsdCorner is not ("top-left" or "top-right" or "bottom-left" or "bottom-right")) OsdCorner = "bottom-right";
        OsdDuration = double.IsFinite(OsdDuration) ? Math.Clamp(Math.Round(OsdDuration * 2) / 2, 1, 3) : 1.5;
        if (!double.IsFinite(ThermalLimit) || ThermalLimit is < 60 or > 105) ThermalLimit = 85;
        if (!double.IsFinite(ThermalRestore) || ThermalRestore < 50 || ThermalRestore >= ThermalLimit)
            ThermalRestore = Math.Max(50, ThermalLimit - 10);
        LastUpdateCheck ??= "";

        // PERFBOOSTMODE: допустимы только официальные значения 0–6.
        BoostEcoAc = Math.Clamp(BoostEcoAc, 0, 6);
        BoostEcoDc = Math.Clamp(BoostEcoDc, 0, 6);
        BoostBalanceAc = Math.Clamp(BoostBalanceAc, 0, 6);
        BoostBalanceDc = Math.Clamp(BoostBalanceDc, 0, 6);
        BoostMaxAc = Math.Clamp(BoostMaxAc, 0, 6);
        BoostMaxDc = Math.Clamp(BoostMaxDc, 0, 6);

        // Горячие клавиши: только известные действия; недостающие заполняются значениями по умолчанию.
        var hotkeys = new Dictionary<string, string>();
        foreach (var (action, fallback) in DefaultHotkeys)
        {
            var value = Hotkeys is not null && Hotkeys.TryGetValue(action, out var stored) ? stored ?? "" : fallback;
            hotkeys[action] = value.Length == 0 || HotkeyGesture.TryParse(value, out _) ? value : fallback;
        }
        Hotkeys = hotkeys;

        // Миграция 3.1 → 3.2: одна игра переходит в список, старое поле очищается при следующем сохранении.
        GamePaths ??= new List<string>();
        if (GamePaths.Count == 0 && !string.IsNullOrWhiteSpace(GamePath)) GamePaths.Add(GamePath);
        GamePath = null;
        GamePaths = GamePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim().Trim('"'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Режимы игр: только игры из списка и только разрешённые значения; сравнение путей без учёта регистра.
        var gameModes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (GameBoostModes is not null)
        {
            foreach (var (rawPath, mode) in GameBoostModes)
            {
                if (string.IsNullOrWhiteSpace(rawPath) || !AllowedGameBoostModes.Contains(mode)) continue;
                var path = rawPath.Trim().Trim('"');
                var listed = GamePaths.FirstOrDefault(game => string.Equals(game, path, StringComparison.OrdinalIgnoreCase));
                if (listed is not null) gameModes[listed] = mode;
            }
        }
        GameBoostModes = gameModes;

        FullscreenExclusions ??= new List<string>(DefaultFullscreenExclusions);
        FullscreenExclusions = FullscreenExclusions
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(FullscreenWatcher.NormalizeName)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        ReturnDelaySeconds = Math.Clamp(ReturnDelaySeconds, 0, 30);
        EcoMaxStateAc = Math.Clamp(EcoMaxStateAc, 5, 100);
        EcoMaxStateDc = Math.Clamp(EcoMaxStateDc, 5, 100);
        CoolingEco = NormalizeCooling(CoolingEco);
        CoolingBalance = NormalizeCooling(CoolingBalance);
        CoolingMax = NormalizeCooling(CoolingMax);

        Backup ??= new Dictionary<string, PowerSnapshot>();
        ThermalOverrides ??= new Dictionary<string, PowerSnapshot>();
        History ??= new List<HistoryEntry>();
        History.RemoveAll(entry => entry is null);
        foreach (var entry in History)
            if (entry.ColorKey is not ("green" or "red" or "yellow" or "blue")) entry.ColorKey = "blue";
        EventItems.Clear();
        foreach (var entry in History.TakeLast(100).Reverse()) EventItems.Add(entry);
    }

    private static string NormalizeCooling(string? value) => value is "active" or "passive" ? value : "keep";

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
    private static readonly object Gate = new();
    private byte[]? _observed;
    private bool _loaded;
    private bool _valid;

    public SettingsStore() : this(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "CPUBoostSwitch", "settings.json")) { }

    internal SettingsStore(string path) => FilePath = path;

    public string FilePath { get; }
    public bool RecoveredBackup { get; private set; }
    public string? LoadWarning { get; private set; }
    public string? LastSaveError { get; private set; }
    public event Action<string>? SaveFailed;

    private static AppSettings Parse(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        var value = JsonSerializer.Deserialize<AppSettings>(input, JsonOptions)
            ?? throw new JsonException();
        value.Normalize();
        return value;
    }

    public AppSettings Load()
    {
        lock (Gate)
        {
            _loaded = _valid = RecoveredBackup = false;
            LoadWarning = null;
            try
            {
                using var file = new SettingsFile(FilePath);
                _observed = file.Read();
                if (_observed != null)
                {
                    try
                    {
                        var settings = Parse(_observed);
                        _loaded = _valid = true;
                        return settings;
                    }
                    catch (JsonException)
                    {
                        // Do not overwrite an unreadable primary or the last good backup.
                        var copy = $"settings.corrupt-{Guid.NewGuid():N}.json";
                        using (var output = File.Open(Path.Combine(Path.GetDirectoryName(FilePath)!, copy),
                                   FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            output.Write(_observed);
                            output.Flush(true);
                        }
                        LoadWarning = $"Файл настроек повреждён. Копия сохранена как {copy}.";
                    }
                }
                var result = new AppSettings();
                if (file.Read(backup: true) is { } previous)
                {
                    result = Parse(previous);
                    RecoveredBackup = true;
                    LoadWarning = "Настройки восстановлены из резервной копии.";
                }
                if (_observed != null) Salvage(System.Text.Encoding.UTF8.GetString(_observed), result);
                if (result.GameOverride is { } recovered) recovered.NeedsApproval = true;
                result.Normalize();
                _loaded = true;
                return result;
            }
            catch (Exception error)
            {
                // Window_Loaded logs warnings via AddHistory, which itself calls Save.
                // Leave the store read-only until a successful reload.
                LoadWarning = $"Не удалось прочитать настройки. Запись отключена: {error.Message}";
                var defaults = new AppSettings();
                defaults.Normalize();
                return defaults;
            }
        }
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
            if (root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String)
                target.Language = language.GetString() ?? Loc.Auto;
        }
    }

    public bool Save(AppSettings settings)
    {
        string failure;
        lock (Gate)
        {
            try
            {
                if (!_loaded) throw new IOException("Настройки не загружены. Перезапустите приложение.");
                var data = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
                using var file = new SettingsFile(FilePath);
                var current = file.Read();
                if ((current is null) != (_observed is null) || !current.AsSpan().SequenceEqual(_observed))
                    throw new IOException("Настройки изменены другим процессом. Перезапустите приложение.");
                if (_valid && data.AsSpan().SequenceEqual(current))
                {
                    LastSaveError = null;
                    return true;
                }
                if (_valid && current != null) file.Commit(current, backup: true);
                file.Commit(data);
                _observed = data;
                _valid = true;
                LastSaveError = null;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                failure = LastSaveError = error.Message;
            }
        }
        SaveFailed?.Invoke(failure);
        return false;
    }

    // Publish a snapshot transition in memory only if the same state reached disk.
    public bool SaveGameOverride(AppSettings settings, GameSnapshot? next)
    {
        lock (Gate)
        {
            if (!Save(settings.WithGameOverride(next))) return false;
            settings.GameOverride = next;
            return true;
        }
    }

    /// <summary>
    /// Экспорт для переноса на другой ПК. Без данных, привязанных к этому компьютеру: исходных
    /// значений схем питания (по GUID), незавершённых переопределений и журнала.
    /// </summary>
    public void Export(AppSettings settings, string path)
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)
                   ?? throw new InvalidOperationException("Не удалось подготовить настройки к экспорту.");
        copy.Backup = new Dictionary<string, PowerSnapshot>();
        copy.ThermalOverrides = new Dictionary<string, PowerSnapshot>();
        copy.GameOverride = null;
        copy.History = new List<HistoryEntry>();
        copy.LastUpdateCheck = "";
        File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    /// <summary>Читает файл экспорта и проверяет, что это настройки CPU Boost Switch.</summary>
    public AppSettings ReadImport(string path)
    {
        var json = File.ReadAllText(path);
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !(root.TryGetProperty("last_preset", out _) || root.TryGetProperty("auto_power", out _)))
                throw new InvalidDataException("Файл не похож на настройки CPU Boost Switch.");
        }
        return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
               ?? throw new InvalidDataException("Файл не содержит настроек CPU Boost Switch.");
    }
}

internal class PowerSnapshot
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("ac")] public int Ac { get; set; }
    [JsonPropertyName("dc")] public int Dc { get; set; }
    [JsonPropertyName("saved_at")] public string SavedAt { get; set; } = "";
    [JsonPropertyName("throttle_ac")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ThrottleAc { get; set; }
    [JsonPropertyName("throttle_dc")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ThrottleDc { get; set; }
    [JsonPropertyName("cooling_ac")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CoolingAc { get; set; }
    [JsonPropertyName("cooling_dc")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CoolingDc { get; set; }

    [JsonIgnore] public PowerExtras Extras => new(ThrottleAc, ThrottleDc, CoolingAc, CoolingDc);

    public void SetExtras(PowerExtras? extras)
    {
        ThrottleAc = extras?.ThrottleAc;
        ThrottleDc = extras?.ThrottleDc;
        CoolingAc = extras?.CoolingAc;
        CoolingDc = extras?.CoolingDc;
    }
}

internal sealed class GameSnapshot : PowerSnapshot
{
    [JsonPropertyName("needs_approval")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsApproval { get; set; }
    internal GameSnapshot Copy() => (GameSnapshot)MemberwiseClone();
    [JsonPropertyName("restore")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PowerSnapshot? Restore { get; set; }
    [JsonPropertyName("game_extras")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PowerExtras? GameExtras { get; set; }
    [JsonPropertyName("previous_ac")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? PreviousAc { get; set; }
    [JsonPropertyName("previous_dc")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? PreviousDc { get; set; }
    [JsonPropertyName("scheme")] public string Scheme { get; set; } = "";
    [JsonPropertyName("game")] public string Game { get; set; } = "";
    /// <summary>
    /// Режимы, которые включил игровой профиль. По ним после игры проверяется, не сменил ли
    /// пользователь режим вручную. Нет значения (снимок из 3.2) — игровой режим был 2/2.
    /// </summary>
    [JsonPropertyName("target_ac")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? TargetAc { get; set; }
    [JsonPropertyName("target_dc")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? TargetDc { get; set; }

    [JsonIgnore] public (int Ac, int Dc) Target => (TargetAc ?? 2, TargetDc ?? 2);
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

/// <summary>
/// Дополнительные параметры схемы: максимальное состояние процессора (PROCTHROTTLEMAX, %) и
/// политика охлаждения (SYSCOOLPOL: 0 — пассивная, 1 — активная). null — не менять / неизвестно.
/// </summary>
internal sealed record PowerExtras(int? ThrottleAc, int? ThrottleDc, int? CoolingAc, int? CoolingDc)
{
    public static readonly PowerExtras None = new(null, null, null, null);
    public bool IsEmpty => ThrottleAc is null && ThrottleDc is null && CoolingAc is null && CoolingDc is null;
}

internal sealed record PowerScheme(string Guid, string Name);
internal sealed record CpuTelemetry(double? Load, double? FrequencyMhz, double? TemperatureC, bool? OnAc, string? TemperatureSource = null);
