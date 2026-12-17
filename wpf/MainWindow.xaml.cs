using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;
using DrawingIcon = System.Drawing.Icon;

namespace CPUBoostSwitch;

public partial class MainWindow : Window
{
    private static readonly IReadOnlyDictionary<string, (string Name, int Ac, int Dc)> Presets =
        new Dictionary<string, (string, int, int)>
        {
            ["eco"] = ("Экономия", 0, 0),
            ["balance"] = ("Баланс", 2, 0),
            ["max"] = ("Максимум", 2, 2),
        };

    private const string StartupTaskName = "CPU Boost Switch - Apply profile";
    // Пространство имён XML-схемы задач Планировщика Windows.
    private const string TaskSchemaNamespace = "http" + "://schemas" + ".microsoft.com/windows/2004/02/mit/task";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private const int HotkeyEco = 0xB001;
    private const int HotkeyBalance = 0xB002;
    private const int HotkeyMax = 0xB003;
    private const int HotkeyToggle = 0xB004;
    private static readonly Color OsdGreen = Color.FromRgb(0x4D, 0xC4, 0x7C);
    private static readonly Color OsdBlue = Color.FromRgb(0x4B, 0x91, 0xFF);
    private static readonly Color OsdRed = Color.FromRgb(0xF0, 0x6D, 0x74);

    private readonly SettingsStore _store = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _themeTimer;
    private readonly Dictionary<string, TextBlock> _monitorValues = new();
    private readonly Dictionary<string, DrawingIcon> _trayIcons = new();
    private FrameworkElement? _homePage;
    private WinForms.NotifyIcon? _tray;
    private HotkeyManager? _hotkeys;
    private OsdWindow? _osd;
    private UpdateInfo? _pendingUpdate;
    private PowerScheme? _scheme;
    private (int Ac, int Dc)? _modes;
    private string? _powerStateError;
    private CpuTelemetry? _lastTelemetry;
    private string? _lastAutoKey;
    private bool? _lastPowerSource;
    private bool _thermalActive;
    private bool _thermalSensorWarned;
    private bool _gameWasRunning;
    private bool _gameRestoreBusy;
    private bool _updatingUi;
    private bool _telemetryBusy;
    private bool _lastError;
    private bool _realExit;
    private bool _startupLaunch;
    private bool _applyBusy;
    private bool _updateBusy;
    private string _activePage = "home";
    private string _themeSignature = "";
    private DateTime _nextGameApplyAttempt = DateTime.MinValue;
    private DateTime _nextThermalRestoreAttempt = DateTime.MinValue;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version is { } version ? version.ToString(3) : "—";

    /// <summary>Окно сразу уходит в трей: запуск при входе в Windows или «Запускать свёрнутым».</summary>
    internal bool StartsHidden { get; }

    public MainWindow()
    {
        InitializeComponent();
        _settings = _store.Load();
        _thermalActive = _settings.ThermalOverrides.Count > 0;
        var args = Environment.GetCommandLineArgs();
        _startupLaunch = args.Any(arg => arg.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        StartsHidden = _settings.StartMinimized || App.IsSilentStart(args);
        TelemetryService.PreferPreciseSensors = _settings.SensorSource == "precise";
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _telemetryTimer.Tick += async (_, _) => await RefreshTelemetryAsync();
        _themeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _themeTimer.Tick += (_, _) => RefreshSystemTheme();
        _homePage = PageHost.Content as FrameworkElement;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        ApplyDwmEffects();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyTheme();
        UpdateNavigation("home");
        RefreshEvents();
        InitializeTray();

        if (_store.LoadWarning is { } warning)
        {
            AddHistory(warning, "yellow");
            SetFooterWarning(warning);
        }

        if (StartsHidden) HideToTray();
        UpdateTray();
        RegisterHotkeys();

        await RefreshPowerStateAsync();

        if (_settings.ApplyStartup && !_startupLaunch)
        {
            // Пересоздаём задачу при обычном запуске: так старые задачи (с ограничениями
            // по батарее и 72 часами) автоматически обновятся до новых параметров.
            try { await Task.Run(() => SetStartupTask(true)); }
            catch (Exception error) { SetFooter("Автозапуск: " + error.Message, true); }
        }

        if (_startupLaunch && _settings.ApplyStartup)
        {
            await RecoverGameOverrideAsync();
            if (!_gameWasRunning) await ApplyStartupProfileAsync();
        }

        _telemetryTimer.Start();
        _ = RefreshTelemetryAsync();
        _themeTimer.Start();

        if (_settings.CheckUpdates) _ = CheckForUpdatesOnStartupAsync();
    }

    internal void ShowFromAnotherInstance() => ShowWindow();

    private void ApplyDwmEffects()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var backdrop = 1; // DWMSBT_NONE: непрозрачный фон без Mica
            var rounded = 2; // DWMWCP_ROUND
            var dark = IsDarkTheme() ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref rounded, sizeof(int));
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    private void ApplyTheme()
    {
        var windowsTheme = ReadWindowsTheme();
        var systemAccent = ReadSystemAccent();
        _themeSignature = $"{windowsTheme}|{systemAccent}";

        var dark = _settings.ThemeMode == "dark" || (_settings.ThemeMode == "system" && windowsTheme == "dark");
        var colors = dark
            ? new Dictionary<string, string>
            {
                ["WindowBrush"] = "#171B22", ["SidebarBrush"] = "#1D222B", ["CardBrush"] = "#222832",
                ["CardAltBrush"] = "#2C3440", ["TextBrush"] = "#F1F4F8", ["MutedBrush"] = "#A4AFBF",
                ["BorderBrush"] = "#394352", ["AccentBrush"] = "#4B91FF", ["AccentHoverBrush"] = "#3578E8",
                ["AccentSoftBrush"] = "#253A56", ["GoodBrush"] = "#4DC47C", ["GoodSoftBrush"] = "#1E3B2B",
                ["BadBrush"] = "#F06D74", ["WarnBrush"] = "#F0AE56",
            }
            : new Dictionary<string, string>
            {
                ["WindowBrush"] = "#EEF4FC", ["SidebarBrush"] = "#F7FAFF", ["CardBrush"] = "#FCFDFF",
                ["CardAltBrush"] = "#E7F0FC", ["TextBrush"] = "#101828", ["MutedBrush"] = "#65738A",
                ["BorderBrush"] = "#D7E1EF", ["AccentBrush"] = "#0878E8", ["AccentHoverBrush"] = "#0866C8",
                ["AccentSoftBrush"] = "#E2EEFF", ["GoodBrush"] = "#16884C", ["GoodSoftBrush"] = "#E6F6ED",
                ["BadBrush"] = "#C6353E", ["WarnBrush"] = "#C67912",
            };

        if (_settings.UseWindowsAccent && systemAccent is not null) colors["AccentBrush"] = systemAccent;
        foreach (var (key, color) in colors) Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        WindowSurface.Background = (Brush)Resources["WindowBrush"];
        ThemeButton.Content = dark ? "\uE706" : "\uE793";
        ThemeButton.Foreground = (Brush)Resources["TextBrush"];
        CloseButton.MouseEnter -= CloseButton_MouseEnter;
        CloseButton.MouseEnter += CloseButton_MouseEnter;
        ApplyDwmEffects();
        UpdateNavigation(_activePage);
        // Только перекрашиваем уже известное состояние — без обращения к схеме питания.
        UpdatePowerStateUi();
    }

    private static string ReadWindowsTheme()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0 ? "dark" : "light";
        }
        catch { return "light"; }
    }

    private static string? ReadSystemAccent()
    {
        try
        {
            var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "ColorizationColor", null);
            if (value is int signed) return $"#{(signed >> 16) & 255:X2}{(signed >> 8) & 255:X2}{signed & 255:X2}";
            if (value is long longValue)
            {
                var color = unchecked((uint)longValue);
                return $"#{(color >> 16) & 255:X2}{(color >> 8) & 255:X2}{color & 255:X2}";
            }
        }
        catch { }
        return null;
    }

    private bool IsDarkTheme() => _settings.ThemeMode == "dark" || (_settings.ThemeMode == "system" && ReadWindowsTheme() == "dark");

    private void RefreshSystemTheme()
    {
        // Перерисовываем только если тема или акцент Windows действительно изменились.
        if (_settings.ThemeMode != "system" && !_settings.UseWindowsAccent) return;
        var signature = $"{ReadWindowsTheme()}|{ReadSystemAccent()}";
        if (signature != _themeSignature) ApplyTheme();
    }

    private void CloseButton_MouseEnter(object sender, MouseEventArgs e)
    {
        CloseButton.Background = new SolidColorBrush(Color.FromRgb(196, 54, 64));
        CloseButton.Foreground = Brushes.White;
    }

    private void InitializeTray()
    {
        try
        {
            _tray = new WinForms.NotifyIcon
            {
                Text = "CPU Boost Switch",
                Icon = LoadTrayIcon("off"),
                Visible = true,
            };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Включить CPU Boost", null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("max", "Включён из системного трея"))));
            menu.Items.Add("Выключить CPU Boost", null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("eco", "Выключен из системного трея"))));
            menu.Items.Add("Баланс", null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("balance", "Выбран профиль «Баланс» из трея"))));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Открыть CPU Boost Switch", null, (_, _) => Dispatcher.Invoke(ShowWindow));
            menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(ExitApplication));
            _tray.ContextMenuStrip = menu;
            _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Dispatcher.Invoke(ShowWindow); };
        }
        catch (Exception error)
        {
            _lastError = true;
            SetFooter("Системный трей недоступен: " + error.Message, true);
        }
    }

    private DrawingIcon LoadTrayIcon(string state)
    {
        if (_trayIcons.TryGetValue(state, out var cached)) return cached;
        try
        {
            var name = $"CPUBoostSwitch.tray_{state}.ico";
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            DrawingIcon icon;
            if (stream is not null)
            {
                using var source = new DrawingIcon(stream);
                icon = (DrawingIcon)source.Clone();
            }
            else icon = (DrawingIcon)System.Drawing.SystemIcons.Application.Clone();
            _trayIcons[state] = icon;
            return icon;
        }
        catch { return System.Drawing.SystemIcons.Application; }
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        var state = _lastError || _thermalActive ? "error"
            : (_settings.AutoPower || _settings.GameEnabled || _settings.ThermalEnabled || _settings.ApplyStartup) ? "auto"
            : _modes is { } modes && (modes.Ac != 0 || modes.Dc != 0) ? "on" : "off";
        _tray.Icon = LoadTrayIcon(state);
        var caption = state switch { "error" => "Ошибка или температурная защита", "auto" => "Автоматический режим", "on" => "CPU Boost включён", _ => "CPU Boost выключен" };
        _tray.Text = "CPU Boost Switch — " + caption;
    }

    private void Notify(string title, string message, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        if (_settings.Notifications && _tray is { Visible: true })
        {
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = message.Length > 200 ? message[..200] : message;
            _tray.BalloonTipIcon = icon;
            _tray.ShowBalloonTip(3500);
        }
    }

    private void ShowOsd(string title, string text, Color accent)
    {
        if (!_settings.OsdEnabled) return;
        try
        {
            _osd ??= new OsdWindow();
            _osd.ShowMessage(title, text, accent);
        }
        catch (Exception error) { App.WriteCrashLog("OSD", error); }
    }

    // ---------- Горячие клавиши ----------

    private void RegisterHotkeys()
    {
        try
        {
            _hotkeys ??= new HotkeyManager(this);
            _hotkeys.UnregisterAll();
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Hotkeys", error);
            return;
        }
        if (!_settings.HotkeysEnabled) return;

        var failures = new List<string>();
        void Add(int id, uint key, string label, Action action)
        {
            var failure = _hotkeys!.RegisterCtrlAlt(id, key, label, action);
            if (failure is not null) failures.Add(failure);
        }

        Add(HotkeyEco, 0x31, "Ctrl+Alt+1", () => { _ = HotkeyPresetAsync("eco"); });
        Add(HotkeyBalance, 0x32, "Ctrl+Alt+2", () => { _ = HotkeyPresetAsync("balance"); });
        Add(HotkeyMax, 0x33, "Ctrl+Alt+3", () => { _ = HotkeyPresetAsync("max"); });
        Add(HotkeyToggle, 0x42, "Ctrl+Alt+B", () => { _ = HotkeyToggleAsync(); });

        // Конфликт одной комбинации не мешает работе остальных.
        foreach (var failure in failures) AddHistory("Горячая клавиша " + failure, "yellow");
        if (failures.Count > 0) SetFooterWarning("Часть горячих клавиш занята другими программами — подробности в журнале");
    }

    private async Task HotkeyPresetAsync(string preset)
    {
        var name = Presets[preset].Name;
        var applied = await ApplyPresetAsync(preset, $"Горячая клавиша: режим «{name}»", quiet: true);
        if (applied && _modes is { } modes)
            ShowOsd($"CPU Boost: {name}", $"От сети: {ModeDescription(modes.Ac)} · От батареи: {ModeDescription(modes.Dc)}",
                preset == "eco" ? OsdBlue : OsdGreen);
        else
            ShowOsd("CPU Boost: режим не применён", FooterStatus.Text, OsdRed);
    }

    /// <summary>Ctrl+Alt+B: Boost выкл ↔ последний режим с Boost («Баланс» или «Максимум»).</summary>
    private async Task HotkeyToggleAsync()
    {
        if (_modes is null) await RefreshPowerStateAsync();
        var boostOff = _modes is { } modes && modes.Ac == 0 && modes.Dc == 0;
        await HotkeyPresetAsync(boostOff ? _settings.LastBoostPreset : "eco");
    }

    // ---------- Состояние питания ----------

    /// <summary>Читает схему и режимы в фоне, затем обновляет интерфейс.</summary>
    private async Task RefreshPowerStateAsync()
    {
        try
        {
            var (scheme, modes) = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                return (activeScheme, PowerControl.ReadModes(activeScheme.Guid));
            });
            _scheme = scheme;
            _modes = modes;
            if (_powerStateError is not null)
            {
                _powerStateError = null;
                _lastError = false;
            }
            UpdatePowerStateUi();
            UpdateTray();
        }
        catch (Exception error)
        {
            _powerStateError = error.Message;
            _lastError = true;
            UpdatePowerStateUi();
            SetFooter("Не удалось прочитать CPU Boost: " + error.Message, true);
        }
    }

    /// <summary>Перерисовывает карточку состояния по уже известным данным.</summary>
    private void UpdatePowerStateUi()
    {
        if (_powerStateError is not null)
        {
            SchemeValue.Text = "Не удалось определить";
            BoostStateText.Text = "Состояние недоступно";
            BoostStateText.Foreground = (Brush)Resources["BadBrush"];
            BoostStateDescription.Text = _powerStateError;
            return;
        }
        if (_scheme is null || _modes is null) return;

        SchemeValue.Text = _scheme.Name;
        var (ac, dc) = _modes.Value;
        var state = ac == 0 && dc == 0 ? "Выключен" : ac != 0 && dc != 0 ? "Включён" : "Частично включён";
        BoostStateText.Text = "CPU Boost " + state.ToLowerInvariant();
        BoostStateText.Foreground = (Brush)Resources[ac == 0 && dc == 0 ? "MutedBrush" : ac != 0 && dc != 0 ? "GoodBrush" : "WarnBrush"];
        BoostStateDescription.Text = $"От сети: {ModeDescription(ac)}   ·   От батареи: {ModeDescription(dc)}";
        _updatingUi = true;
        try
        {
            BoostToggle.IsChecked = ac != 0 || dc != 0;
            AcPowerText.Text = $"CPU Boost: {(ac == 0 ? "Выключен" : "Включён")}";
            DcPowerText.Text = $"CPU Boost: {(dc == 0 ? "Выключен" : "Включён")}";
            AcPowerText.Foreground = (Brush)Resources[ac == 0 ? "BadBrush" : "GoodBrush"];
            DcPowerText.Foreground = (Brush)Resources[dc == 0 ? "BadBrush" : "GoodBrush"];
            SelectPreset(_modes.Value);
        }
        finally { _updatingUi = false; }
    }

    private static string ModeDescription(int mode) => mode switch
    {
        0 => "Выключен", 1 => "Включён", 2 => "Агрессивный", 3 => "Эффективный",
        4 => "Эффективный агрессивный", _ => $"Режим {mode}",
    };

    private void SelectPreset((int Ac, int Dc) modes)
    {
        var selected = modes == (0, 0) ? "eco" : modes == (2, 0) ? "balance" : modes == (2, 2) ? "max" : "";
        SetPresetCard(EcoPresetButton, EcoPresetDot, selected == "eco");
        SetPresetCard(BalancePresetButton, BalancePresetDot, selected == "balance");
        SetPresetCard(MaxPresetButton, MaxPresetDot, selected == "max");
    }

    private void SetPresetCard(Button button, System.Windows.Shapes.Ellipse dot, bool selected)
    {
        button.BorderBrush = (Brush)Resources[selected ? "AccentBrush" : "BorderBrush"];
        button.Background = (Brush)Resources[selected ? "AccentSoftBrush" : "CardBrush"];
        dot.Fill = selected ? (Brush)Resources["AccentBrush"] : Brushes.Transparent;
    }

    /// <param name="preset">
    /// Ключ профиля, который запоминается для применения при входе в Windows.
    /// Для временных режимов (игра, температура, восстановление) передавайте null.
    /// </param>
    /// <param name="quiet">Не показывать всплывающее уведомление трея (например, когда показывается OSD).</param>
    private async Task<bool> ApplyModesAsync(int ac, int dc, string description, string? preset = null, bool thermalAction = false, bool quiet = false)
    {
        if (_applyBusy)
        {
            SetFooter("Подождите, применяются настройки…");
            return false;
        }
        _applyBusy = true;
        SetFooter("Применение настроек…");
        try
        {
            var (scheme, current) = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                return (activeScheme, PowerControl.ReadModes(activeScheme.Guid));
            });
            _scheme = scheme;
            _modes = current;
            if (!thermalAction && !IsTemperatureAllowed(ac, dc))
            {
                SetFooter("Boost не включён: проверьте температуру процессора.", true);
                if (!quiet) Notify("CPU Boost не включён", "Температура выше установленного предела.", WinForms.ToolTipIcon.Warning);
                return false;
            }
            if (current != (ac, dc) && !_settings.Backup.ContainsKey(scheme.Guid))
            {
                _settings.Backup[scheme.Guid] = new PowerSnapshot
                {
                    Name = scheme.Name, Ac = current.Ac, Dc = current.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _store.Save(_settings);
            }
            var verified = await Task.Run(() =>
            {
                if (current != (ac, dc)) PowerControl.ApplyModes(scheme.Guid, ac, dc);
                return PowerControl.ReadModes(scheme.Guid);
            });
            if (verified != (ac, dc)) throw new InvalidOperationException("Повторная проверка не подтвердила выбранные значения.");
            _modes = verified;
            _powerStateError = null;
            if (preset is not null) _settings.LastPreset = preset;
            _store.Save(_settings);
            AddHistory(description, "green");
            SetFooter("Настройки успешно применены");
            UpdatePowerStateUi();
            if (!quiet) Notify("CPU Boost Switch", description);
            return true;
        }
        catch (Exception error)
        {
            SetFooter("Изменение не подтверждено: " + error.Message, true);
            if (!quiet) Notify("Ошибка CPU Boost", error.Message, WinForms.ToolTipIcon.Error);
            await RefreshPowerStateAsync();
            _lastError = true;
            UpdateTray();
            return false;
        }
        finally
        {
            _applyBusy = false;
        }
    }

    private bool IsTemperatureAllowed(int ac, int dc)
    {
        if (ac == 0 && dc == 0) return true;
        if (_thermalActive || !_settings.ThermalEnabled) return !_thermalActive;
        var temperature = _lastTelemetry?.TemperatureC;
        return temperature is null || temperature.Value < _settings.ThermalLimit;
    }

    private async Task<bool> ApplyPresetAsync(string name, string? description = null, bool quiet = false)
    {
        if (!Presets.TryGetValue(name, out var preset)) return false;
        var applied = await ApplyModesAsync(preset.Ac, preset.Dc,
            description ?? $"Выбран режим «{preset.Name}»", name, quiet: quiet);
        if (applied && name != "eco" && _settings.LastBoostPreset != name)
        {
            // Запоминаем для Ctrl+Alt+B: повторное нажатие вернёт именно этот режим.
            _settings.LastBoostPreset = name;
            _store.Save(_settings);
        }
        return applied;
    }

    private async Task TogglePowerSideAsync(bool acSide)
    {
        if (_modes is null) { await RefreshPowerStateAsync(); if (_modes is null) return; }
        var current = _modes.Value;
        var ac = acSide ? (current.Ac == 0 ? 2 : 0) : current.Ac;
        var dc = acSide ? current.Dc : (current.Dc == 0 ? 2 : 0);
        var side = acSide ? "от сети" : "от батареи";
        var enabled = (acSide ? ac : dc) != 0;
        await ApplyModesAsync(ac, dc, $"CPU Boost {(enabled ? "включён" : "выключен")} {side}");
    }

    private async Task RestoreWindowsSettingsAsync()
    {
        if (_scheme is null || !_settings.Backup.TryGetValue(_scheme.Guid, out var snapshot))
        {
            MessageBox.Show(this, "Для текущей схемы ещё нет сохранённых исходных значений.", "Нет резервной копии", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var answer = MessageBox.Show(this,
            $"Вернуть исходные значения CPU Boost для схемы «{snapshot.Name}», сохранённые до первого изменения?",
            "Восстановить настройки Windows", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
            await ApplyModesAsync(snapshot.Ac, snapshot.Dc, $"Восстановлены исходные настройки схемы «{snapshot.Name}»");
    }

    // ---------- Мониторинг и автоматизация ----------

    private static string SensorLabel(string? source) => source switch
    {
        null => "Нет данных",
        "ACPI" => "ACPI (приблизительно)",
        _ => "LibreHardwareMonitor · " + source,
    };

    private async Task RefreshTelemetryAsync()
    {
        if (_telemetryBusy) return;
        _telemetryBusy = true;
        try
        {
            var telemetry = await TelemetryService.ReadAsync();
            _lastTelemetry = telemetry;
            LoadValue.Text = telemetry.Load is { } load ? $"{load:0}%" : "—";
            LoadBar.Value = telemetry.Load ?? 0;
            FrequencyValue.Text = telemetry.FrequencyMhz is { } mhz ? $"{mhz / 1000d:0.0#} ГГц".Replace('.', ',') : "—";
            TemperatureValue.Text = telemetry.TemperatureC is { } temp ? $"{temp:0} °C" : "Недоступна";
            PowerValue.Text = telemetry.OnAc switch { true => "От сети", false => "От батареи", _ => "—" };
            SetMonitorValue("Загрузка процессора", telemetry.Load is { } loadValue ? $"{loadValue:0}%" : "—");
            SetMonitorValue("Частота", telemetry.FrequencyMhz is { } freq ? $"{freq / 1000d:0.00} ГГц".Replace('.', ',') : "—");
            SetMonitorValue("Температура", telemetry.TemperatureC is { } temperature ? $"{temperature:0} °C" : "Датчик недоступен");
            SetMonitorValue("Датчик температуры", SensorLabel(telemetry.TemperatureSource));
            SetMonitorValue("Источник питания", telemetry.OnAc switch { true => "От сети", false => "От батареи", _ => "Не определяется" });
            SetMonitorValue("Активная схема", _scheme?.Name ?? "Не определяется");
            await CheckAutomationAsync(telemetry);
            UpdateTray();
        }
        catch (Exception error)
        {
            SetFooter("Мониторинг: " + error.Message, true);
        }
        finally { _telemetryBusy = false; }
    }

    private void SetMonitorValue(string key, string value)
    {
        if (_monitorValues.TryGetValue(key, out var target)) target.Text = value;
    }

    private async Task CheckAutomationAsync(CpuTelemetry telemetry)
    {
        if (telemetry.OnAc != _lastPowerSource)
        {
            if (_lastPowerSource is not null && telemetry.OnAc is not null)
            {
                var message = telemetry.OnAc.Value ? "Подключено зарядное устройство" : "Отключено зарядное устройство";
                AddHistory(message, "blue");
                Notify("Источник питания изменён", message);
            }
            _lastPowerSource = telemetry.OnAc;
            _lastAutoKey = null;
        }

        if (_settings.ThermalEnabled)
        {
            if (telemetry.TemperatureC is { } temperature)
            {
                _thermalSensorWarned = false;
                await CheckThermalLimitAsync(temperature);
            }
            else if (!_thermalActive && !_thermalSensorWarned)
            {
                // Отсутствие датчика — не ошибка приложения: предупреждаем один раз и не красим трей.
                _thermalSensorWarned = true;
                SetFooterWarning("Температурная защита не работает: датчик температуры недоступен");
            }
        }
        else if (_thermalActive && DateTime.UtcNow >= _nextThermalRestoreAttempt)
        {
            await RestoreThermalOverridesAsync();
        }

        var gamePath = _settings.GameEnabled ? _settings.GamePath : "";
        var gameRunning = !string.IsNullOrWhiteSpace(gamePath) && await Task.Run(() => IsGameRunning(gamePath));
        if (gameRunning && !_gameWasRunning)
        {
            _gameWasRunning = true;
            _nextGameApplyAttempt = DateTime.MinValue;
            if (_settings.GameOverride is null && _scheme is not null && _modes is { } current)
            {
                _settings.GameOverride = new GameSnapshot
                {
                    Scheme = _scheme.Guid, Name = _scheme.Name, Ac = current.Ac, Dc = current.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _store.Save(_settings);
            }
            var title = "Обнаружена игра: " + Path.GetFileName(gamePath);
            AddHistory(title, "blue");
            Notify("Игровой профиль", $"Запущена {Path.GetFileName(gamePath)}. Применяю «Максимум».");
        }
        if (gameRunning)
        {
            if (_modes is { } modes && modes != (2, 2) && !_thermalActive && !_applyBusy
                && DateTime.UtcNow >= _nextGameApplyAttempt)
            {
                // Игровой режим временный: preset = null, чтобы не перезаписать профиль автозапуска.
                if (await ApplyModesAsync(2, 2, "Игровой профиль: включён режим «Максимум»", quiet: true))
                    ShowOsd("Игровой профиль", $"{Path.GetFileName(gamePath)} — режим «Максимум»", OsdGreen);
                else
                    _nextGameApplyAttempt = DateTime.UtcNow + RetryDelay; // без спама каждые 0,5 с
            }
        }
        else if (_gameWasRunning || _settings.GameOverride is not null)
        {
            await FinishGameProfileAsync();
        }

        if (!gameRunning && _settings.AutoPower && telemetry.OnAc is { } onAc && _scheme is not null && !_applyBusy)
        {
            var preset = onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile;
            var key = $"{onAc}:{_scheme.Guid}";
            var desired = Presets[preset];
            if (_lastAutoKey != key && _modes != (desired.Ac, desired.Dc))
            {
                var action = onAc ? "при подключении зарядки" : "при переходе на батарею";
                if (await ApplyModesAsync(desired.Ac, desired.Dc, $"Профиль «{desired.Name}» применён {action}", preset)) _lastAutoKey = key;
            }
            else if (_lastAutoKey != key) _lastAutoKey = key;
        }
    }

    private async Task CheckThermalLimitAsync(double temperature)
    {
        if (_scheme is null || _modes is null) await RefreshPowerStateAsync();
        if (_scheme is null || _modes is null) return;
        if (temperature >= _settings.ThermalLimit)
        {
            _thermalActive = true;
            if (_modes.Value != (0, 0) && !_settings.ThermalOverrides.ContainsKey(_scheme.Guid))
            {
                var scheme = _scheme;
                _settings.ThermalOverrides[scheme.Guid] = new PowerSnapshot
                {
                    Name = scheme.Name, Ac = _modes.Value.Ac, Dc = _modes.Value.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _store.Save(_settings);
                if (await ApplyModesAsync(0, 0, $"Boost выключен: температура достигла {temperature:0} °C", thermalAction: true))
                {
                    SetFooter($"Защита: Boost выключен при {temperature:0} °C", true);
                    Notify("CPU Boost автоматически выключен", $"Температура процессора достигла {temperature:0} °C.", WinForms.ToolTipIcon.Warning);
                }
                else
                {
                    _settings.ThermalOverrides.Remove(scheme.Guid);
                    _thermalActive = _settings.ThermalOverrides.Count > 0;
                    _store.Save(_settings);
                }
            }
        }
        else if (temperature <= _settings.ThermalLimit - 5 && _thermalActive && DateTime.UtcNow >= _nextThermalRestoreAttempt)
        {
            await RestoreThermalOverridesAsync();
        }
    }

    private async Task RestoreThermalOverridesAsync()
    {
        var failed = false;
        foreach (var entry in _settings.ThermalOverrides.ToArray())
        {
            try
            {
                var schemeGuid = entry.Key;
                var snapshot = entry.Value;
                await Task.Run(() =>
                {
                    if (PowerControl.ReadModes(schemeGuid) == (0, 0))
                        PowerControl.ApplyModes(schemeGuid, snapshot.Ac, snapshot.Dc);
                });
                _settings.ThermalOverrides.Remove(schemeGuid);
                AddHistory($"Температура снизилась: восстановлен CPU Boost ({snapshot.Name})", "green");
            }
            catch (Exception error)
            {
                failed = true;
                SetFooter("Не удалось восстановить режим после охлаждения: " + error.Message, true);
            }
        }
        _nextThermalRestoreAttempt = failed ? DateTime.UtcNow + RetryDelay : DateTime.MinValue;
        _thermalActive = _settings.ThermalOverrides.Count > 0;
        _store.Save(_settings);
        await RefreshPowerStateAsync();
    }

    private static string? GetProcessPath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = 4096;
            var buffer = new StringBuilder(size);
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>
    /// Ищет процесс игры по полному пути. Путь читается через QueryFullProcessImageName:
    /// это дешевле MainModule и работает для 64/32-битных процессов. Если путь узнать
    /// нельзя, процесс НЕ считается игрой.
    /// </summary>
    private static bool IsGameRunning(string gamePath)
    {
        try
        {
            var fullPath = Path.GetFullPath(gamePath);
            var name = Path.GetFileNameWithoutExtension(fullPath);
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    var processPath = GetProcessPath(process.Id);
                    if (processPath is not null && string.Equals(Path.GetFullPath(processPath), fullPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private async Task FinishGameProfileAsync()
    {
        if (_gameRestoreBusy) return;
        _gameRestoreBusy = true;
        try
        {
            var snapshot = _settings.GameOverride;
            if (snapshot is not null)
            {
                try
                {
                    var desiredAc = snapshot.Ac;
                    var desiredDc = snapshot.Dc;
                    if (_settings.AutoPower && _lastPowerSource is { } onAc)
                    {
                        var autoPreset = Presets[onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile];
                        desiredAc = autoPreset.Ac;
                        desiredDc = autoPreset.Dc;
                    }
                    var schemeGuid = snapshot.Scheme;
                    await Task.Run(() =>
                    {
                        if (PowerControl.ReadModes(schemeGuid) == (2, 2))
                            PowerControl.ApplyModes(schemeGuid, desiredAc, desiredDc);
                    });
                    AddHistory("Игра закрыта: восстановлен предыдущий профиль", "green");
                    Notify("Игровой профиль завершён", "Предыдущий режим CPU Boost восстановлен.");
                }
                catch (Exception error) { SetFooter("Не удалось восстановить режим после игры: " + error.Message, true); }
            }
            _settings.GameOverride = null;
            _gameWasRunning = false;
            _lastAutoKey = null;
            _nextGameApplyAttempt = DateTime.MinValue;
            _store.Save(_settings);
            await RefreshPowerStateAsync();
        }
        finally { _gameRestoreBusy = false; }
    }

    private async Task RecoverGameOverrideAsync()
    {
        var snapshot = _settings.GameOverride;
        if (snapshot is null) return;
        var gamePath = _settings.GameEnabled ? _settings.GamePath : "";
        if (!string.IsNullOrWhiteSpace(gamePath) && await Task.Run(() => IsGameRunning(gamePath)))
        {
            _gameWasRunning = true;
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                if (PowerControl.ReadModes(snapshot.Scheme) == (2, 2))
                    PowerControl.ApplyModes(snapshot.Scheme, snapshot.Ac, snapshot.Dc);
            });
            _settings.GameOverride = null;
            _store.Save(_settings);
            AddHistory("Восстановлен профиль после незавершённого запуска игры", "yellow");
        }
        catch (Exception error) { SetFooter("Восстановление игрового профиля: " + error.Message, true); }
    }

    private async Task ApplyStartupProfileAsync()
    {
        try
        {
            var state = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                var modes = PowerControl.ReadModes(activeScheme.Guid);
                var wmi = TelemetryService.ReadWmi();
                return (Scheme: activeScheme, Current: modes, Wmi: wmi, OnAc: TelemetryService.ReadOnAc());
            });
            var scheme = state.Scheme;
            var current = state.Current;
            _lastTelemetry = new CpuTelemetry(null, state.Wmi.FrequencyMhz, state.Wmi.TemperatureC, state.OnAc);

            var presetKey = _settings.AutoPower && state.OnAc is { } onAc
                ? (onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile)
                : _settings.LastPreset;
            var preset = Presets[presetKey];
            var tooHot = state.Wmi.TemperatureC is { } temperature && _settings.ThermalEnabled && temperature >= _settings.ThermalLimit;
            var desired = tooHot ? (Ac: 0, Dc: 0) : (Ac: preset.Ac, Dc: preset.Dc);

            if (tooHot && current != (0, 0))
            {
                _settings.ThermalOverrides[scheme.Guid] = new PowerSnapshot
                {
                    Name = scheme.Name, Ac = preset.Ac, Dc = preset.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _thermalActive = true;
            }
            if (current != desired)
            {
                if (!_settings.Backup.ContainsKey(scheme.Guid))
                    _settings.Backup[scheme.Guid] = new PowerSnapshot { Name = scheme.Name, Ac = current.Ac, Dc = current.Dc, SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture) };
                await Task.Run(() => PowerControl.ApplyModes(scheme.Guid, desired.Ac, desired.Dc));
                _settings.LastPreset = presetKey;
                _settings.AddEvent(tooHot
                        ? "При входе в Windows Boost выключен: температура выше порога"
                        : $"При входе в Windows применён профиль «{preset.Name}»",
                    tooHot ? "yellow" : "green");
            }
            _store.Save(_settings);
            await RefreshPowerStateAsync();
            RefreshEvents();
        }
        catch (Exception error)
        {
            SetFooter("Профиль при входе не применён: " + error.Message, true);
        }
    }

    // ---------- Обновления ----------

    private async Task CheckForUpdatesOnStartupAsync()
    {
        // Не чаще раза в 12 часов и не сразу после старта.
        if (DateTime.TryParse(_settings.LastUpdateCheck, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
            && DateTime.UtcNow - last.ToUniversalTime() < TimeSpan.FromHours(12))
            return;
        await Task.Delay(TimeSpan.FromSeconds(15));
        try
        {
            var info = await UpdateService.CheckAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            _store.Save(_settings);
            if (info is null) return;
            _pendingUpdate = info;
            AddHistory($"Доступна новая версия {info.Version}", "blue");
            Notify("Доступно обновление", $"CPU Boost Switch {info.Version}. Откройте «О программе», чтобы обновиться.");
            if (_activePage == "about") NavigateTo("about");
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Update check", error);
        }
    }

    private static string CopyKindText() => UpdateService.IsInstalledCopy()
        ? "Установленная копия: обновление через установщик."
        : "Портативная копия: exe будет заменён новой версией.";

    private async Task CheckForUpdatesAsync(TextBlock status, Button check, Button apply)
    {
        check.IsEnabled = false;
        status.Text = "Проверка обновлений…";
        try
        {
            var info = await UpdateService.CheckAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            _store.Save(_settings);
            _pendingUpdate = info;
            if (info is null)
            {
                status.Text = $"Установлена последняя версия ({AppVersion}).";
                apply.Visibility = Visibility.Collapsed;
            }
            else
            {
                status.Text = $"Доступна версия {info.Version}. {CopyKindText()}";
                apply.Content = $"Обновить до {info.Version}";
                apply.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error)
        {
            status.Text = "Не удалось проверить обновления: " + error.Message;
        }
        finally { check.IsEnabled = true; }
    }

    private async Task ApplyUpdateAsync(TextBlock status, Button apply)
    {
        if (_pendingUpdate is not { } info || _updateBusy) return;
        var installed = UpdateService.IsInstalledCopy();
        var answer = MessageBox.Show(this,
            $"Скачать и установить CPU Boost Switch {info.Version}?\n\n" +
            (installed
                ? "Программа закроется, обновится через установщик и запустится снова."
                : "Портативный exe будет заменён новой версией, после чего программа перезапустится."),
            "Обновление", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _updateBusy = true;
        apply.IsEnabled = false;
        status.Text = "Загрузка обновления…";
        try
        {
            var file = await UpdateService.DownloadVerifiedAsync(info, installed);
            status.Text = "Контрольная сумма SHA-256 совпала. Установка…";
            AddHistory($"Обновление до {info.Version}: файл загружен и проверен (SHA-256)", "green");
            UpdateService.ScheduleApply(file, installed);
            ExitApplication();
        }
        catch (Exception error)
        {
            status.Text = "Обновление не выполнено: " + error.Message;
            AddHistory("Обновление не выполнено: " + error.Message, "red");
            if (MessageBox.Show(this, "Открыть страницу релиза, чтобы скачать обновление вручную?", "Обновление",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                UpdateService.OpenReleasePage(info);
        }
        finally
        {
            _updateBusy = false;
            apply.IsEnabled = true;
        }
    }

    // ---------- Журнал и строка состояния ----------

    private void AddHistory(string text, string color)
    {
        _settings.AddEvent(text, color);
        _store.Save(_settings);
        RefreshEvents();
        UpdateTray();
    }

    private void RefreshEvents()
    {
        RecentEvents.ItemsSource = _settings.EventItems.Take(4).ToList();
    }

    private void SetFooter(string message, bool error = false)
    {
        FooterStatus.Text = message;
        FooterStatus.Foreground = (Brush)Resources[error ? "BadBrush" : "GoodBrush"];
        _lastError = error;
        UpdateTray();
    }

    /// <summary>Предупреждение в строке состояния без перевода трея в состояние ошибки.</summary>
    private void SetFooterWarning(string message)
    {
        FooterStatus.Text = message;
        FooterStatus.Foreground = (Brush)Resources["WarnBrush"];
    }

    // ---------- Автозапуск ----------

    /// <summary>
    /// Создаёт или удаляет задачу автозапуска. Задача описывается XML, потому что
    /// у schtasks /Create без XML по умолчанию: не запускаться от батареи,
    /// останавливаться при переходе на батарею и завершаться через 72 часа.
    /// Вызывается из фонового потока — не обращается к интерфейсу.
    /// </summary>
    private static void SetStartupTask(bool enabled)
    {
        if (!enabled)
        {
            RunSchtasks(new[] { "/Delete", "/F", "/TN", StartupTaskName }, throwOnError: false);
            return;
        }

        var exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Не удалось определить путь к приложению.");
        var xmlPath = Path.Combine(Path.GetTempPath(), $"CPUBoostSwitch_task_{Guid.NewGuid():N}.xml");
        File.WriteAllText(xmlPath, BuildStartupTaskXml(exe, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
        try
        {
            RunSchtasks(new[] { "/Create", "/F", "/TN", StartupTaskName, "/XML", xmlPath }, throwOnError: true);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    private static string BuildStartupTaskXml(string exePath, string userId)
    {
        var exe = SecurityElement.Escape(exePath);
        var user = SecurityElement.Escape(userId);
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""{TaskSchemaNamespace}"">
  <RegistrationInfo>
    <Description>CPU Boost Switch: применение профиля CPU Boost при входе в Windows.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{exe}</Command>
      <Arguments>--startup</Arguments>
    </Exec>
  </Actions>
</Task>";
    }

    private static void RunSchtasks(IEnumerable<string> arguments, bool throwOnError)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(true); } catch { }
            if (throwOnError) throw new TimeoutException("Планировщик заданий не ответил вовремя.");
            return;
        }
        process.WaitForExit();
        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0 && throwOnError)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
    }

    // ---------- Страницы ----------

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string page) NavigateTo(page);
    }

    private void NavigateTo(string page)
    {
        _activePage = page;
        PageTitle.Text = page switch
        {
            "home" => "Главная", "profiles" => "Профили", "settings" => "Настройки",
            "monitoring" => "Мониторинг", "history" => "Журнал", _ => "О программе",
        };
        UpdateNavigation(page);
        PageHost.Content = page == "home" ? _homePage : BuildPage(page);
        PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        if (page == "monitoring") _ = RefreshTelemetryAsync();
    }

    private void UpdateNavigation(string selected)
    {
        var nav = new Dictionary<string, Button>
        {
            ["home"] = NavHome, ["profiles"] = NavProfiles, ["settings"] = NavSettings,
            ["monitoring"] = NavMonitoring, ["history"] = NavHistory, ["about"] = NavAbout,
        };
        foreach (var (key, button) in nav)
        {
            button.Background = (Brush)Resources[key == selected ? "AccentSoftBrush" : "SidebarBrush"];
            button.Foreground = (Brush)Resources[key == selected ? "AccentBrush" : "TextBrush"];
            button.FontWeight = key == selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private FrameworkElement BuildPage(string page)
    {
        var body = new StackPanel { Margin = new Thickness(26, 12, 26, 20) };
        switch (page)
        {
            case "profiles":
                AddPageHeading(body, "Готовые режимы", "Выберите, как процессор будет работать от сети и батареи.");
                foreach (var key in new[] { "eco", "balance", "max" })
                {
                    var profile = Presets[key];
                    var button = new Button { Style = (Style)FindResource("CardButton"), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    var row = new DockPanel();
                    var apply = new Button { Style = (Style)FindResource("FlatButton"), Content = "Применить", Tag = key, Margin = new Thickness(12, 0, 0, 0) };
                    apply.Click += async (_, _) => await ApplyPresetAsync((string)apply.Tag, $"Применён профиль «{profile.Name}»");
                    DockPanel.SetDock(apply, Dock.Right);
                    row.Children.Add(apply);
                    var description = key switch
                    {
                        "eco" => "Boost выключен от сети и батареи. Горячая клавиша: Ctrl+Alt+1.",
                        "balance" => "Boost включён при работе от сети и выключен от батареи. Горячая клавиша: Ctrl+Alt+2.",
                        _ => "Boost включён для обоих источников питания. Горячая клавиша: Ctrl+Alt+3.",
                    };
                    row.Children.Add(Paragraph(profile.Name, 18, true, "TextBrush"));
                    var cardContent = new StackPanel();
                    cardContent.Children.Add(row);
                    cardContent.Children.Add(Paragraph(description, 14, false, "MutedBrush", new Thickness(0, 8, 0, 0)));
                    button.Content = cardContent;
                    body.Children.Add(button);
                }
                break;
            case "settings": BuildSettingsPage(body); break;
            case "monitoring": BuildMonitoringPage(body); break;
            case "history": BuildHistoryPage(body); break;
            default: BuildAboutPage(body); break;
        }
        var sv = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        sv.SetResourceReference(Control.BackgroundProperty, "WindowBrush");
        return sv;
    }

    private void BuildAboutPage(StackPanel body)
    {
        AddPageHeading(body, "CPU Boost Switch", "Настройка режима усиления процессора Windows.");
        AddCard(body, Paragraph($"Версия {AppVersion} · WPF · Windows 11 / Windows 10", 16, true, "TextBrush"));

        var updateCard = CardPanel(body, "ОБНОВЛЕНИЯ");
        var status = Paragraph(_pendingUpdate is { } pending
                ? $"Доступна версия {pending.Version}. {CopyKindText()}"
                : "Новые версии загружаются из GitHub Releases и проверяются по SHA-256.",
            14, false, "MutedBrush", new Thickness(0, 0, 0, 10));
        updateCard.Children.Add(status);
        var buttons = new WrapPanel();
        var check = new Button { Content = "Проверить обновления", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button
        {
            Content = _pendingUpdate is { } next ? $"Обновить до {next.Version}" : "Обновить",
            Style = (Style)FindResource("FlatButton"),
            Visibility = _pendingUpdate is null ? Visibility.Collapsed : Visibility.Visible,
        };
        check.Click += async (_, _) => await CheckForUpdatesAsync(status, check, apply);
        apply.Click += async (_, _) => await ApplyUpdateAsync(status, apply);
        buttons.Children.Add(check);
        buttons.Children.Add(apply);
        updateCard.Children.Add(buttons);
        var auto = MakeCheckBox("Проверять обновления при запуске (не чаще раза в 12 часов)", _settings.CheckUpdates);
        auto.Margin = new Thickness(0, 10, 0, 0);
        auto.Checked += (_, _) => { _settings.CheckUpdates = true; _store.Save(_settings); };
        auto.Unchecked += (_, _) => { _settings.CheckUpdates = false; _store.Save(_settings); };
        updateCard.Children.Add(auto);

        AddCard(body, Paragraph("Интерфейс построен на WPF. На Windows 11 окно получает скруглённые углы, а в тёмной теме — тёмный заголовок.", 14, false, "MutedBrush"));
    }

    private void BuildSettingsPage(StackPanel body)
    {
        AddPageHeading(body, "Автоматизация и запуск", "Настройте поведение приложения под свой компьютер.");

        var powerCard = CardPanel(body, "ПРОФИЛЬ ПИТАНИЯ");
        var autoPower = MakeCheckBox("Автоматически менять профиль при подключении и отключении зарядки", _settings.AutoPower);
        autoPower.Checked += (_, _) => { _settings.AutoPower = true; _lastAutoKey = null; SaveAndLog("Автоматический профиль по источнику питания включён"); };
        autoPower.Unchecked += (_, _) => { _settings.AutoPower = false; _lastAutoKey = null; SaveAndLog("Автоматический профиль по источнику питания выключен"); };
        powerCard.Children.Add(autoPower);
        powerCard.Children.Add(ProfileSelector("При подключении зарядки", _settings.AutoAcProfile, value => { _settings.AutoAcProfile = value; _lastAutoKey = null; SaveAndLog("Обновлён профиль при подключении зарядки"); }));
        powerCard.Children.Add(ProfileSelector("При работе от батареи", _settings.AutoDcProfile, value => { _settings.AutoDcProfile = value; _lastAutoKey = null; SaveAndLog("Обновлён профиль при работе от батареи"); }));

        var hotkeyCard = CardPanel(body, "ГОРЯЧИЕ КЛАВИШИ И OSD");
        var hotkeys = MakeCheckBox("Глобальные горячие клавиши (работают и в играх)", _settings.HotkeysEnabled);
        hotkeys.Checked += (_, _) =>
        {
            _settings.HotkeysEnabled = true;
            _store.Save(_settings);
            AddHistory("Горячие клавиши включены", "blue");
            RegisterHotkeys();
        };
        hotkeys.Unchecked += (_, _) =>
        {
            _settings.HotkeysEnabled = false;
            _store.Save(_settings);
            _hotkeys?.UnregisterAll();
            AddHistory("Горячие клавиши выключены", "blue");
        };
        hotkeyCard.Children.Add(hotkeys);
        hotkeyCard.Children.Add(Paragraph(
            "Ctrl+Alt+1 — Экономия · Ctrl+Alt+2 — Баланс · Ctrl+Alt+3 — Максимум\nCtrl+Alt+B — Boost вкл/выкл (возвращает последний режим с Boost)",
            12, false, "MutedBrush", new Thickness(0, 6, 0, 8)));
        var osd = MakeCheckBox("Показывать OSD при смене режима горячей клавишей и запуске игры", _settings.OsdEnabled);
        osd.Checked += (_, _) => { _settings.OsdEnabled = true; _store.Save(_settings); ShowOsd("OSD включён", "Так будет выглядеть уведомление", OsdBlue); };
        osd.Unchecked += (_, _) => { _settings.OsdEnabled = false; _store.Save(_settings); };
        hotkeyCard.Children.Add(osd);

        var thermalCard = CardPanel(body, "ТЕМПЕРАТУРНАЯ ЗАЩИТА");
        var thermal = MakeCheckBox("Временно выключать Boost при высокой температуре", _settings.ThermalEnabled);
        thermal.Checked += (_, _) => { _settings.ThermalEnabled = true; _thermalSensorWarned = false; _store.Save(_settings); AddHistory("Защита по температуре включена", "yellow"); };
        thermal.Unchecked += async (_, _) =>
        {
            _settings.ThermalEnabled = false;
            _store.Save(_settings);
            AddHistory("Защита по температуре выключена", "blue");
            if (_thermalActive) await RestoreThermalOverridesAsync();
        };
        thermalCard.Children.Add(thermal);
        var limitRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        limitRow.Children.Add(Paragraph("Порог (60–105 °C)", 14, false, "MutedBrush"));
        var limit = new TextBox { Text = FormatLimit(_settings.ThermalLimit), Width = 70, Padding = new Thickness(8), Margin = new Thickness(10, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        limit.LostFocus += (_, _) => SaveThermalLimit(limit);
        limit.KeyDown += (_, keyEvent) => { if (keyEvent.Key == Key.Enter) SaveThermalLimit(limit); };
        DockPanel.SetDock(limit, Dock.Right);
        limitRow.Children.Add(limit);
        thermalCard.Children.Add(limitRow);
        thermalCard.Children.Add(Paragraph("После охлаждения на 5 °C прежний режим будет восстановлен.", 12, false, "MutedBrush", new Thickness(0, 10, 0, 0)));

        BuildSensorCard(body);

        var gameCard = CardPanel(body, "ИГРОВОЙ ПРОФИЛЬ");
        var game = MakeCheckBox("Включать «Максимум», пока запущена выбранная игра", _settings.GameEnabled);
        game.Checked += (_, _) => { _settings.GameEnabled = true; _store.Save(_settings); AddHistory("Игровой профиль включён", "blue"); };
        game.Unchecked += async (_, _) =>
        {
            _settings.GameEnabled = false;
            _store.Save(_settings);
            AddHistory("Игровой профиль выключен", "blue");
            if (_gameWasRunning || _settings.GameOverride is not null) await FinishGameProfileAsync();
        };
        gameCard.Children.Add(game);
        var gameRow = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
        var browse = new Button { Content = "Выбрать .exe", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => BrowseGame();
        DockPanel.SetDock(browse, Dock.Right);
        gameRow.Children.Add(browse);
        var gamePath = new TextBox { Text = _settings.GamePath, Padding = new Thickness(9), VerticalContentAlignment = VerticalAlignment.Center };
        gamePath.LostFocus += (_, _) => { _settings.GamePath = gamePath.Text.Trim().Trim('"'); _store.Save(_settings); };
        gameRow.Children.Add(gamePath);
        gameCard.Children.Add(gameRow);
        gameCard.Children.Add(Paragraph("При закрытии игры приложение вернёт прежние значения CPU Boost.", 12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));

        var startCard = CardPanel(body, "ЗАПУСК И УВЕДОМЛЕНИЯ");
        var startup = MakeCheckBox("Запускать вместе с Windows и применять профиль (без запроса UAC)", _settings.ApplyStartup);
        startup.Checked += async (_, _) => await ChangeStartupAsync(true, startup);
        startup.Unchecked += async (_, _) => await ChangeStartupAsync(false, startup);
        startCard.Children.Add(startup);
        var startMin = MakeCheckBox("Запускать свёрнутым в системный трей", _settings.StartMinimized);
        startMin.Checked += (_, _) => { _settings.StartMinimized = true; _store.Save(_settings); };
        startMin.Unchecked += (_, _) => { _settings.StartMinimized = false; _store.Save(_settings); };
        startCard.Children.Add(startMin);
        var minToTray = MakeCheckBox("Сворачивать в трей при закрытии окна", _settings.MinimizeToTray);
        minToTray.Checked += (_, _) => { _settings.MinimizeToTray = true; _store.Save(_settings); };
        minToTray.Unchecked += (_, _) => { _settings.MinimizeToTray = false; _store.Save(_settings); };
        startCard.Children.Add(minToTray);
        var notifications = MakeCheckBox("Показывать системные уведомления", _settings.Notifications);
        notifications.Checked += (_, _) => { _settings.Notifications = true; _store.Save(_settings); };
        notifications.Unchecked += (_, _) => { _settings.Notifications = false; _store.Save(_settings); };
        startCard.Children.Add(notifications);

        var appearanceCard = CardPanel(body, "ВНЕШНИЙ ВИД");
        var accentChoice = MakeCheckBox("Использовать системный акцент Windows", _settings.UseWindowsAccent);
        accentChoice.Checked += (_, _) => { _settings.UseWindowsAccent = true; _store.Save(_settings); ApplyTheme(); };
        accentChoice.Unchecked += (_, _) => { _settings.UseWindowsAccent = false; _store.Save(_settings); ApplyTheme(); };
        appearanceCard.Children.Add(accentChoice);
        appearanceCard.Children.Add(Paragraph("Цветовая тема", 14, false, "MutedBrush"));
        var themeChoice = new ComboBox { Width = 220, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        themeChoice.Items.Add(new ComboBoxItem { Content = "Светлая", Tag = "light" });
        themeChoice.Items.Add(new ComboBoxItem { Content = "Тёмная", Tag = "dark" });
        themeChoice.Items.Add(new ComboBoxItem { Content = "Как в Windows", Tag = "system" });
        themeChoice.SelectedIndex = _settings.ThemeMode switch { "dark" => 1, "system" => 2, _ => 0 };
        themeChoice.SelectionChanged += (_, _) =>
        {
            if (themeChoice.SelectedItem is ComboBoxItem item && item.Tag is string mode)
            {
                _settings.ThemeMode = mode;
                _store.Save(_settings);
                ApplyTheme();
            }
        };
        appearanceCard.Children.Add(themeChoice);

        var powerSettings = new Button { Content = "Открыть параметры питания Windows", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        powerSettings.Click += OpenPowerSettings_Click;
        body.Children.Add(powerSettings);
    }

    private void BuildSensorCard(StackPanel body)
    {
        var card = CardPanel(body, "ДАТЧИКИ ТЕМПЕРАТУРЫ");
        var row = new DockPanel { LastChildFill = false };
        row.Children.Add(Paragraph("Источник температуры", 14, false, "MutedBrush"));
        var source = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Right };
        source.Items.Add(new ComboBoxItem { Content = "Точные (LibreHardwareMonitor)", Tag = "precise" });
        source.Items.Add(new ComboBoxItem { Content = "Стандартные (ACPI)", Tag = "acpi" });
        source.SelectedIndex = _settings.SensorSource == "acpi" ? 1 : 0;
        source.SelectionChanged += (_, _) =>
        {
            if (source.SelectedItem is not ComboBoxItem item || item.Tag is not string value || value == _settings.SensorSource) return;
            _settings.SensorSource = value;
            TelemetryService.PreferPreciseSensors = value == "precise";
            _store.Save(_settings);
            AddHistory(value == "precise" ? "Источник температуры: точные датчики" : "Источник температуры: ACPI", "blue");
        };
        DockPanel.SetDock(source, Dock.Right);
        row.Children.Add(source);
        card.Children.Add(row);

        var installed = SensorService.IsPawnIoInstalled();
        var status = Paragraph(installed
                ? "Драйвер PawnIO установлен: используются точные датчики (CPU Package у Intel, Tctl/Tdie у AMD)."
                : "Драйвер PawnIO не установлен — температура берётся из ACPI и может отличаться от реальной.",
            12, false, "MutedBrush", new Thickness(0, 10, 0, 8));
        card.Children.Add(status);
        var install = new Button
        {
            Content = "Установить драйвер PawnIO",
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = installed ? Visibility.Collapsed : Visibility.Visible,
        };
        install.Click += async (_, _) => await InstallPawnIoAsync(install, status);
        card.Children.Add(install);
        card.Children.Add(Paragraph(
            "PawnIO — подписанный драйвер от namazso, ставится отдельно через winget (пакет namazso.PawnIO). Без него программа работает с ACPI.",
            12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));
    }

    private async Task InstallPawnIoAsync(Button button, TextBlock status)
    {
        button.IsEnabled = false;
        try
        {
            PawnIoInstallResult result;
            if (SensorService.IsPawnIoInstalled())
            {
                // Драйвер уже поставлен вручную — достаточно переоткрыть библиотеку датчиков.
                SensorService.Reinitialize();
                result = PawnIoInstallResult.Installed;
            }
            else
            {
                status.Text = "Установка PawnIO через winget… Это может занять до минуты.";
                result = await SensorService.InstallPawnIoAsync();
            }

            if (result == PawnIoInstallResult.Installed)
            {
                var (temperature, sensor) = await Task.Run(() => SensorService.ReadCpuTemperature());
                if (temperature is not null)
                {
                    status.Text = $"PawnIO установлен. Датчик: {sensor}, {temperature:0} °C.";
                    button.Visibility = Visibility.Collapsed;
                    AddHistory($"Установлен драйвер PawnIO: точные датчики ({sensor})", "green");
                }
                else
                {
                    status.Text = "PawnIO установлен, но датчики пока не читаются. Перезапустите программу.";
                    AddHistory("Установлен драйвер PawnIO", "green");
                }
            }
            else
            {
                status.Text = "winget недоступен или установка не удалась — открыта официальная страница PawnIO. После установки нажмите кнопку ещё раз.";
                AddHistory("PawnIO: winget не сработал, открыта страница загрузки", "yellow");
            }
        }
        catch (Exception error)
        {
            status.Text = "Не удалось установить PawnIO: " + error.Message;
            App.WriteCrashLog("PawnIO", error);
        }
        finally { button.IsEnabled = true; }
    }

    private void BuildMonitoringPage(StackPanel body)
    {
        AddPageHeading(body, "Мониторинг процессора", "Показания Windows обновляются каждые 0,5 секунды.");
        foreach (var (key, title, note) in new[]
        {
            ("Загрузка процессора", "Загрузка процессора", "На основе времени работы системных потоков Windows"),
            ("Частота", "Частота", "Базовая частота × счётчик «% Processor Performance», как в диспетчере задач"),
            ("Температура", "Температура", "Точные датчики через LibreHardwareMonitor и PawnIO, иначе ACPI"),
            ("Датчик температуры", "Датчик температуры", "Источник показаний; переключается в «Настройках»"),
            ("Источник питания", "Источник питания", "Состояние адаптера питания"),
            ("Активная схема", "Активная схема питания", "Схема питания Windows, используемая сейчас"),
        })
        {
            var card = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 10) };
            var stack = new StackPanel();
            stack.Children.Add(Paragraph(title, 14, true, "TextBrush"));
            var value = Paragraph("Ожидание…", 24, true, "AccentBrush", new Thickness(0, 5, 0, 0));
            stack.Children.Add(value);
            stack.Children.Add(Paragraph(note, 12, false, "MutedBrush", new Thickness(0, 4, 0, 0)));
            card.Child = stack;
            body.Children.Add(card);
            _monitorValues[key] = value;
        }
    }

    private void BuildHistoryPage(StackPanel body)
    {
        AddPageHeading(body, "Журнал событий", "Изменения профилей, состояния питания и автоматизации.");
        var clear = new Button { Content = "Очистить журнал", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 10) };
        clear.Click += (_, _) => { _settings.History.Clear(); _settings.EventItems.Clear(); _store.Save(_settings); RefreshEvents(); };
        body.Children.Add(clear);
        var card = new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(12, 6, 12, 6) };
        card.Child = new ItemsControl { ItemsSource = _settings.EventItems, ItemTemplate = (DataTemplate)FindResource("EventTemplate") };
        body.Children.Add(card);
    }

    private StackPanel CardPanel(StackPanel parent, string title)
    {
        var card = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 11) };
        var stack = new StackPanel();
        stack.Children.Add(Paragraph(title, 12, true, "MutedBrush", new Thickness(0, 0, 0, 6)));
        card.Child = stack;
        parent.Children.Add(card);
        return stack;
    }

    private Border AddCard(StackPanel parent, UIElement child)
    {
        var border = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 10), Child = child };
        parent.Children.Add(border);
        return border;
    }

    private CheckBox MakeCheckBox(string text, bool value)
    {
        return new CheckBox { Content = text, IsChecked = value, Style = (Style)FindResource("CheckBoxStyle") };
    }

    private UIElement ProfileSelector(string label, string value, Action<string> change)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        row.Children.Add(Paragraph(label, 14, false, "MutedBrush"));
        var combo = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Right, Tag = value };
        foreach (var item in Presets) combo.Items.Add(new ComboBoxItem { Content = item.Value.Name, Tag = item.Key });
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem selected && selected.Tag is string key) change(key); };
        DockPanel.SetDock(combo, Dock.Right);
        row.Children.Add(combo);
        return row;
    }

    private TextBlock Paragraph(string text, double size, bool bold, string brush, Thickness? margin = null)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), TextWrapping = TextWrapping.Wrap,
            Margin = margin ?? new Thickness(0),
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private void AddPageHeading(StackPanel body, string title, string description)
    {
        body.Children.Add(Paragraph(title, 30, true, "TextBrush", new Thickness(0, 0, 0, 2)));
        body.Children.Add(Paragraph(description, 14, false, "MutedBrush", new Thickness(0, 0, 0, 16)));
    }

    private static string FormatLimit(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    private void SaveThermalLimit(TextBox input)
    {
        // Принимаем и «85,5», и «85.5» — независимо от раскладки и языка Windows.
        var text = input.Text.Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value) || value is < 60 or > 105)
        {
            input.Text = FormatLimit(_settings.ThermalLimit);
            SetFooterWarning("Порог температуры: введите число от 60 до 105");
            return;
        }
        value = Math.Round(value, 1);
        input.Text = FormatLimit(value);
        if (Math.Abs(value - _settings.ThermalLimit) < 0.05) return;
        _settings.ThermalLimit = value;
        _store.Save(_settings);
        AddHistory($"Порог температурной защиты: {FormatLimit(value)} °C", "blue");
    }

    private void BrowseGame()
    {
        var dialog = new OpenFileDialog { Title = "Выберите исполняемый файл игры", Filter = "Приложения Windows (*.exe)|*.exe|Все файлы (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        _settings.GamePath = dialog.FileName;
        _settings.GameEnabled = true;
        _store.Save(_settings);
        AddHistory("Игра для профиля: " + Path.GetFileName(dialog.FileName), "blue");
        NavigateTo("settings");
    }

    private async Task ChangeStartupAsync(bool enabled, CheckBox control)
    {
        // Откат флажка ниже снова вызывает Checked/Unchecked — такие вызовы игнорируем.
        if (_updatingUi) return;
        var previous = _settings.ApplyStartup;
        if (previous == enabled) return;
        control.IsEnabled = false;
        try
        {
            await Task.Run(() => SetStartupTask(enabled));
            _settings.ApplyStartup = enabled;
            _store.Save(_settings);
            AddHistory("Применение профиля при входе в Windows " + (enabled ? "включено" : "выключено"), "blue");
        }
        catch (Exception error)
        {
            _updatingUi = true;
            try { control.IsChecked = previous; }
            finally { _updatingUi = false; }
            MessageBox.Show(this, error.Message, "Не удалось изменить запуск", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            control.IsEnabled = true;
        }
    }

    private void SaveAndLog(string message)
    {
        _store.Save(_settings);
        AddHistory(message, "blue");
        UpdateTray();
    }

    // ---------- Окно и выход ----------

    private void HideToTray()
    {
        if (_tray is null)
        {
            // Трея нет — оставляем окно доступным на панели задач.
            ShowInTaskbar = true;
            WindowState = WindowState.Minimized;
            return;
        }
        Hide();
        SetFooter("Приложение работает в системном трее");
    }

    private void ShowWindow()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ReleaseResources()
    {
        _telemetryTimer.Stop();
        _themeTimer.Stop();
        _hotkeys?.Dispose();
        _hotkeys = null;
        _osd?.Close();
        _osd = null;
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        foreach (var icon in _trayIcons.Values) icon.Dispose();
        _trayIcons.Clear();
    }

    private async void ExitApplication()
    {
        _realExit = true;
        _telemetryTimer.Stop();
        _themeTimer.Stop();
        if (_gameWasRunning || _settings.GameOverride is not null) await FinishGameProfileAsync();
        ReleaseResources();
        Close();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_realExit && _settings.MinimizeToTray && _tray is not null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        ReleaseResources();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && _tray is not null) HideToTray();
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var currentlyDark = IsDarkTheme();
        _settings.ThemeMode = currentlyDark ? "light" : "dark";
        _store.Save(_settings);
        ApplyTheme();
        if (_activePage == "settings") NavigateTo("settings");
    }

    private async void BoostToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || BoostToggle.IsChecked is null) return;
        await ApplyPresetAsync(BoostToggle.IsChecked.Value ? "max" : "eco",
            BoostToggle.IsChecked.Value ? "CPU Boost включён для сети и батареи" : "CPU Boost выключен для сети и батареи");
    }

    private async void EcoPreset_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync("eco");
    private async void BalancePreset_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync("balance");
    private async void MaxPreset_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync("max");
    private async void AcPower_Click(object sender, RoutedEventArgs e) => await TogglePowerSideAsync(true);
    private async void DcPower_Click(object sender, RoutedEventArgs e) => await TogglePowerSideAsync(false);
    private async void RestoreWindows_Click(object sender, RoutedEventArgs e) => await RestoreWindowsSettingsAsync();
    private void ShowHistory_Click(object sender, RoutedEventArgs e) => NavigateTo("history");

    private void OpenPowerSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(PowerControl.OpenPowerSettingsUri) { UseShellExecute = true }); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Не удалось открыть параметры", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTray) HideToTray();
        else WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
