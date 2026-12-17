using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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

    private readonly SettingsStore _store = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _themeTimer;
    private readonly Dictionary<string, TextBlock> _monitorValues = new();
    private readonly Dictionary<string, DrawingIcon> _trayIcons = new();
    private FrameworkElement? _homePage;
    private WinForms.NotifyIcon? _tray;
    private PowerScheme? _scheme;
    private (int Ac, int Dc)? _modes;
    private CpuTelemetry? _lastTelemetry;
    private string? _lastAutoKey;
    private bool? _lastPowerSource;
    private bool _thermalActive;
    private bool _gameWasRunning;
    private bool _updatingUi;
    private bool _telemetryBusy;
    private bool _lastError;
    private bool _realExit;
    private bool _startupLaunch;
    private string _activePage = "home";
    private bool _applyBusy;

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmColorizationParams
    {
        public uint ColorizationColor;
        public uint ColorizationAfterglow;
        public uint ColorizationColorBalance;
        public uint ColorizationAfterglowBalance;
        public uint ColorizationBlurBalance;
        public uint ColorizationGlassReflectionIntensity;
        public uint ColorizationOpaqueBlend;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    public MainWindow()
    {
        InitializeComponent();
        _settings = _store.Load();
        _thermalActive = _settings.ThermalOverrides.Count > 0;
        _startupLaunch = Environment.GetCommandLineArgs().Any(arg => arg.Equals("--startup", StringComparison.OrdinalIgnoreCase));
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

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyTheme();
        UpdateNavigation("home");
        RefreshPowerState();
        RefreshEvents();
        InitializeTray();
        _telemetryTimer.Start();
        _ = RefreshTelemetryAsync();
        _themeTimer.Start();

        if (_settings.ApplyStartup && !_startupLaunch)
        {
            try { SetStartupTask(true); }
            catch (Exception error) { SetFooter("Автозапуск: " + error.Message, true); }
        }

        if (_startupLaunch && _settings.ApplyStartup)
        {
            RecoverGameOverride();
            if (!_gameWasRunning) ApplyStartupProfile();
        }

        if (_settings.StartMinimized || Environment.GetCommandLineArgs().Any(arg => arg.Equals("--tray", StringComparison.OrdinalIgnoreCase)))
            HideToTray();
        UpdateTray();
    }

    private void ApplyDwmEffects()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var mica = 1; // DWMSBT_NONE: opaque surfaces, no Mica film
            var rounded = 2; // DWMWCP_ROUND
            var dark = IsDarkTheme() ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref rounded, sizeof(int));
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    private void ApplyTheme()
    {
        var dark = _settings.ThemeMode == "dark" || (_settings.ThemeMode == "system" && ReadWindowsTheme() == "dark");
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

        var systemAccent = _settings.UseWindowsAccent ? ReadSystemAccent() : null;
        if (systemAccent is not null) colors["AccentBrush"] = systemAccent;
        foreach (var (key, color) in colors) Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        WindowSurface.Background = (Brush)Resources["WindowBrush"];
        ThemeButton.Content = dark ? "\uE706" : "\uE793";
        ThemeButton.Foreground = (Brush)Resources["TextBrush"];
        CloseButton.MouseEnter -= CloseButton_MouseEnter;
        CloseButton.MouseEnter += CloseButton_MouseEnter;
        ApplyDwmEffects();
        UpdateNavigation(_activePage);
        RefreshPowerState();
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
        if (_settings.ThemeMode == "system") ApplyTheme();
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

    private void RefreshPowerState()
    {
        try
        {
            _scheme = PowerControl.GetActiveScheme();
            _modes = PowerControl.ReadModes(_scheme.Guid);
            _lastError = false;
            SchemeValue.Text = _scheme.Name;
            var (ac, dc) = _modes.Value;
            var state = ac == 0 && dc == 0 ? "Выключен" : ac != 0 && dc != 0 ? "Включён" : "Частично включён";
            BoostStateText.Text = "CPU Boost " + state.ToLowerInvariant();
            BoostStateText.Foreground = (Brush)Resources[ac == 0 && dc == 0 ? "MutedBrush" : ac != 0 && dc != 0 ? "GoodBrush" : "WarnBrush"];
            BoostStateDescription.Text = $"От сети: {ModeDescription(ac)}   ·   От батареи: {ModeDescription(dc)}";
            _updatingUi = true;
            BoostToggle.IsChecked = ac != 0 || dc != 0;
            AcPowerText.Text = $"CPU Boost: {(ac == 0 ? "Выключен" : "Включён")}";
            DcPowerText.Text = $"CPU Boost: {(dc == 0 ? "Выключен" : "Включён")}";
            AcPowerText.Foreground = (Brush)Resources[ac == 0 ? "BadBrush" : "GoodBrush"];
            DcPowerText.Foreground = (Brush)Resources[dc == 0 ? "BadBrush" : "GoodBrush"];
            SelectPreset(_modes.Value);
            _updatingUi = false;
            UpdateTray();
        }
        catch (Exception error)
        {
            _updatingUi = false;
            _lastError = true;
            SchemeValue.Text = "Не удалось определить";
            BoostStateText.Text = "Состояние недоступно";
            BoostStateText.Foreground = (Brush)Resources["BadBrush"];
            BoostStateDescription.Text = error.Message;
            SetFooter("Не удалось прочитать CPU Boost: " + error.Message, true);
            UpdateTray();
        }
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

    private async Task<bool> ApplyModesAsync(int ac, int dc, string description, string? preset = null, bool thermalAction = false)
    {
        if (_applyBusy)
        {
            SetFooter("Подождите, применяются настройки…");
            return false;
        }
        if (_scheme is null) { RefreshPowerState(); if (_scheme is null) return false; }
        _applyBusy = true;
        SetFooter("Применение настроек…");
        try
        {
            var (scheme, current) = await Task.Run(() =>
            {
                var s = PowerControl.GetActiveScheme();
                return (s, PowerControl.ReadModes(s.Guid));
            });
            _scheme = scheme;
            _modes = current;
            if (!thermalAction && !IsTemperatureAllowed(ac, dc))
            {
                SetFooter("Boost не включён: проверьте температуру процессора.", true);
                Notify("CPU Boost не включён", "Температура выше установленного предела.", WinForms.ToolTipIcon.Warning);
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
            if (preset is not null) _settings.LastPreset = preset;
            _store.Save(_settings);
            AddHistory(description, "green");
            SetFooter("Настройки успешно применены");
            RefreshPowerState();
            Notify("CPU Boost Switch", description);
            return true;
        }
        catch (Exception error)
        {
            _lastError = true;
            SetFooter("Изменение не подтверждено: " + error.Message, true);
            RefreshPowerState();
            Notify("Ошибка CPU Boost", error.Message, WinForms.ToolTipIcon.Error);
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

    private async Task ApplyPresetAsync(string name, string? description = null)
    {
        if (!Presets.TryGetValue(name, out var preset)) return;
        await ApplyModesAsync(preset.Ac, preset.Dc,
            description ?? $"Выбран режим «{preset.Name}»", name);
    }

    private async Task TogglePowerSideAsync(bool acSide)
    {
        if (_modes is null) { RefreshPowerState(); if (_modes is null) return; }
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
            SetMonitorValue("Источник питания", telemetry.OnAc switch { true => "От сети", false => "От батареи", _ => "Не определяется" });
            SetMonitorValue("Активная схема", _scheme?.Name ?? "Не определяется");
            await CheckAutomationAsync(telemetry);
            UpdateTray();
        }
        catch (Exception error)
        {
            _lastError = true;
            SetFooter("Мониторинг: " + error.Message, true);
            UpdateTray();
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
            if (telemetry.TemperatureC is { } temperature) await CheckThermalLimitAsync(temperature);
            else if (!_thermalActive) SetFooter("Температурный датчик Windows недоступен", true);
        }
        else if (_thermalActive)
        {
            RestoreThermalOverrides();
        }

        var gameRunning = IsSelectedGameRunning();
        if (gameRunning && !_gameWasRunning)
        {
            _gameWasRunning = true;
            if (_settings.GameOverride is null && _scheme is not null && _modes is { } current)
            {
                _settings.GameOverride = new GameSnapshot
                {
                    Scheme = _scheme.Guid, Name = _scheme.Name, Ac = current.Ac, Dc = current.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _store.Save(_settings);
            }
            var title = "Обнаружена игра: " + Path.GetFileName(_settings.GamePath);
            AddHistory(title, "blue");
            Notify("Игровой профиль", $"Запущена {Path.GetFileName(_settings.GamePath)}. Применяю «Максимум».");
        }
        if (gameRunning && _modes is { } modes && modes != (2, 2) && !_thermalActive)
        {
            await ApplyModesAsync(2, 2, "Игровой профиль: включён режим «Максимум»", "max");
        }
        else if (!gameRunning && (_gameWasRunning || _settings.GameOverride is not null))
        {
            FinishGameProfile();
        }

        if (!gameRunning && _settings.AutoPower && telemetry.OnAc is { } onAc && _scheme is not null)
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
        if (_scheme is null || _modes is null) RefreshPowerState();
        if (_scheme is null || _modes is null) return;
        if (temperature >= _settings.ThermalLimit)
        {
            _thermalActive = true;
            if (_modes.Value != (0, 0) && !_settings.ThermalOverrides.ContainsKey(_scheme.Guid))
            {
                _settings.ThermalOverrides[_scheme.Guid] = new PowerSnapshot
                {
                    Name = _scheme.Name, Ac = _modes.Value.Ac, Dc = _modes.Value.Dc,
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
                    _settings.ThermalOverrides.Remove(_scheme.Guid);
                    _store.Save(_settings);
                }
            }
        }
        else if (temperature <= _settings.ThermalLimit - 5 && _thermalActive)
        {
            RestoreThermalOverrides();
        }
    }

    private void RestoreThermalOverrides()
    {
        foreach (var entry in _settings.ThermalOverrides.ToArray())
        {
            try
            {
                if (PowerControl.ReadModes(entry.Key) == (0, 0))
                    PowerControl.ApplyModes(entry.Key, entry.Value.Ac, entry.Value.Dc);
                AddHistory($"Температура снизилась: восстановлен CPU Boost ({entry.Value.Name})", "green");
                _settings.ThermalOverrides.Remove(entry.Key);
            }
            catch (Exception error) { SetFooter("Не удалось восстановить режим после охлаждения: " + error.Message, true); }
        }
        _thermalActive = _settings.ThermalOverrides.Count > 0;
        _store.Save(_settings);
        RefreshPowerState();
    }

    private bool IsSelectedGameRunning()
    {
        if (!_settings.GameEnabled || string.IsNullOrWhiteSpace(_settings.GamePath)) return false;
        try
        {
            var fullPath = Path.GetFullPath(_settings.GamePath);
            var name = Path.GetFileNameWithoutExtension(fullPath);
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        var processPath = process.MainModule?.FileName;
                        if (processPath is not null && string.Equals(Path.GetFullPath(processPath), fullPath, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch { return true; }
                }
            }
        }
        catch { }
        return false;
    }

    private void FinishGameProfile()
    {
        var snapshot = _settings.GameOverride;
        if (snapshot is not null)
        {
            try
            {
                var desired = (snapshot.Ac, snapshot.Dc);
                if (_settings.AutoPower && _lastPowerSource is { } onAc)
                {
                    var autoPreset = Presets[onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile];
                    desired = (autoPreset.Ac, autoPreset.Dc);
                }
                if (PowerControl.ReadModes(snapshot.Scheme) == (2, 2))
                    PowerControl.ApplyModes(snapshot.Scheme, desired.Item1, desired.Item2);
                AddHistory("Игра закрыта: восстановлен предыдущий профиль", "green");
                Notify("Игровой профиль завершён", "Предыдущий режим CPU Boost восстановлен.");
            }
            catch (Exception error) { SetFooter("Не удалось восстановить режим после игры: " + error.Message, true); }
        }
        _settings.GameOverride = null;
        _gameWasRunning = false;
        _lastAutoKey = null;
        _store.Save(_settings);
        RefreshPowerState();
    }

    private void RecoverGameOverride()
    {
        if (_settings.GameOverride is null) return;
        if (IsSelectedGameRunning())
        {
            _gameWasRunning = true;
            return;
        }
        try
        {
            var snapshot = _settings.GameOverride;
            if (snapshot is not null && PowerControl.ReadModes(snapshot.Scheme) == (2, 2))
                PowerControl.ApplyModes(snapshot.Scheme, snapshot.Ac, snapshot.Dc);
            _settings.GameOverride = null;
            _store.Save(_settings);
            AddHistory("Восстановлен профиль после незавершённого запуска игры", "yellow");
        }
        catch (Exception error) { SetFooter("Восстановление игрового профиля: " + error.Message, true); }
    }

    private void ApplyStartupProfile()
    {
        try
        {
            var scheme = PowerControl.GetActiveScheme();
            var current = PowerControl.ReadModes(scheme.Guid);
            var telemetry = TelemetryService.ReadWmi();
            _lastTelemetry = new CpuTelemetry(null, telemetry.FrequencyMhz, telemetry.TemperatureC, null);
            var source = ReadOnAc();
            var presetKey = _settings.AutoPower && source is not null
                ? (source.Value ? _settings.AutoAcProfile : _settings.AutoDcProfile)
                : _settings.LastPreset;
            var preset = Presets[presetKey];
            var desired = telemetry.TemperatureC is { } temperature && _settings.ThermalEnabled && temperature >= _settings.ThermalLimit
                ? (0, 0) : (preset.Ac, preset.Dc);
            if (desired == (0, 0) && current != (0, 0))
            {
                _settings.ThermalOverrides[scheme.Guid] = new PowerSnapshot
                {
                    Name = scheme.Name, Ac = current.Ac, Dc = current.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _thermalActive = true;
            }
            if (current != desired)
            {
                if (!_settings.Backup.ContainsKey(scheme.Guid))
                    _settings.Backup[scheme.Guid] = new PowerSnapshot { Name = scheme.Name, Ac = current.Ac, Dc = current.Dc, SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture) };
                PowerControl.ApplyModes(scheme.Guid, desired.Item1, desired.Item2);
                _settings.LastPreset = presetKey;
                _settings.AddEvent($"При входе в Windows применён профиль «{preset.Name}»", desired == (0, 0) ? "yellow" : "green");
                _store.Save(_settings);
            }
            RefreshPowerState();
            RefreshEvents();
        }
        catch (Exception error)
        {
            _lastError = true;
            SetFooter("Профиль при входе не применён: " + error.Message, true);
        }
    }

    private static bool? ReadOnAc()
    {
        var telemetry = TelemetryService.ReadAsync().GetAwaiter().GetResult();
        return telemetry.OnAc;
    }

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

    private void SetStartupTask(bool enabled)
    {
        var args = new List<string> { "/Create", "/F", "/SC", "ONLOGON", "/TN", "CPU Boost Switch - Apply profile", "/RL", "HIGHEST", "/TR" };
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName
                ?? throw new InvalidOperationException("Не удалось определить путь к приложению.");
            args.Add($"\"{exe}\" --startup");
        }
        else
        {
            args[0] = "/Delete";
            args.RemoveRange(1, args.Count - 1);
            args.Add("/F");
            args.Add("/TN");
            args.Add("CPU Boost Switch - Apply profile");
        }
        using var process = new Process { StartInfo = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(15000);
        if (process.ExitCode != 0 && enabled) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
    }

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
                        "eco" => "Boost выключен от сети и батареи.",
                        "balance" => "Boost включён при работе от сети и выключен от батареи.",
                        _ => "Boost включён для обоих источников питания.",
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
            default:
                AddPageHeading(body, "CPU Boost Switch", "Настройка режима усиления процессора Windows.");
                AddCard(body, Paragraph("Версия 3.0 · WPF · Windows 11 / Windows 10", 16, true, "TextBrush"));
                AddCard(body, Paragraph("Интерфейс построен на WPF и использует нативные эффекты DWM: Mica и скруглённые углы на совместимых версиях Windows.", 14, false, "MutedBrush"));
                break;
        }
        var sv = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        sv.SetResourceReference(Control.BackgroundProperty, "WindowBrush");
        return sv;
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

        var thermalCard = CardPanel(body, "ТЕМПЕРАТУРНАЯ ЗАЩИТА");
        var thermal = MakeCheckBox("Временно выключать Boost при высокой температуре", _settings.ThermalEnabled);
        thermal.Checked += (_, _) => { _settings.ThermalEnabled = true; _store.Save(_settings); AddHistory("Защита по температуре включена", "yellow"); };
        thermal.Unchecked += (_, _) => { _settings.ThermalEnabled = false; RestoreThermalOverrides(); _store.Save(_settings); AddHistory("Защита по температуре выключена", "blue"); };
        thermalCard.Children.Add(thermal);
        var limitRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        limitRow.Children.Add(Paragraph("Порог (60–105 °C)", 14, false, "MutedBrush"));
        var limit = new TextBox { Text = _settings.ThermalLimit.ToString("0", CultureInfo.InvariantCulture), Width = 70, Padding = new Thickness(8), Margin = new Thickness(10, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        limit.LostFocus += (_, _) => SaveThermalLimit(limit);
        limit.KeyDown += (_, keyEvent) => { if (keyEvent.Key == Key.Enter) SaveThermalLimit(limit); };
        DockPanel.SetDock(limit, Dock.Right);
        limitRow.Children.Add(limit);
        thermalCard.Children.Add(limitRow);
        thermalCard.Children.Add(Paragraph("После охлаждения на 5 °C прежний режим будет восстановлен. Нужен доступный датчик температуры ACPI.", 12, false, "MutedBrush", new Thickness(0, 10, 0, 0)));

        var gameCard = CardPanel(body, "ИГРОВОЙ ПРОФИЛЬ");
        var game = MakeCheckBox("Включать «Максимум», пока запущена выбранная игра", _settings.GameEnabled);
        game.Checked += (_, _) => { _settings.GameEnabled = true; _store.Save(_settings); AddHistory("Игровой профиль включён", "blue"); };
        game.Unchecked += (_, _) => { _settings.GameEnabled = false; if (_gameWasRunning) FinishGameProfile(); _store.Save(_settings); AddHistory("Игровой профиль выключен", "blue"); };
        gameCard.Children.Add(game);
        var gameRow = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
        var browse = new Button { Content = "Выбрать .exe", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => BrowseGame();
        DockPanel.SetDock(browse, Dock.Right);
        gameRow.Children.Add(browse);
        var gamePath = new TextBox { Text = _settings.GamePath, Padding = new Thickness(9), VerticalContentAlignment = VerticalAlignment.Center };
        gamePath.LostFocus += (_, _) => { _settings.GamePath = gamePath.Text; _store.Save(_settings); };
        gameRow.Children.Add(gamePath);
        gameCard.Children.Add(gameRow);
        gameCard.Children.Add(Paragraph("При закрытии игры приложение вернёт прежние значения CPU Boost.", 12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));

        var startCard = CardPanel(body, "ЗАПУСК И УВЕДОМЛЕНИЯ");
        var startup = MakeCheckBox("Запускать вместе с Windows и применять профиль", _settings.ApplyStartup);
        startup.Checked += (_, _) => ChangeStartup(true, startup);
        startup.Unchecked += (_, _) => ChangeStartup(false, startup);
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

    private void BuildMonitoringPage(StackPanel body)
    {
        AddPageHeading(body, "Мониторинг процессора", "Показания Windows обновляются каждые 0,5 секунды.");
        foreach (var (key, title, note) in new[]
        {
            ("Загрузка процессора", "Загрузка процессора", "На основе времени работы системных потоков Windows"),
            ("Частота", "Частота", "Текущая частота из Win32_Processor"),
            ("Температура", "Температура", "Датчик ACPI Windows; доступен не на каждом устройстве"),
            ("Источник питания", "Источник питания", "Состояние адаптера питания"),
            ("Активная схема", "Активная схема питания", "Схема powercfg, используемая сейчас"),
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

    private void SaveThermalLimit(TextBox input)
    {
        if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value is < 60 or > 105)
        {
            input.Text = _settings.ThermalLimit.ToString("0", CultureInfo.InvariantCulture);
            return;
        }
        _settings.ThermalLimit = value;
        _store.Save(_settings);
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

    private void ChangeStartup(bool enabled, CheckBox control)
    {
        var previous = _settings.ApplyStartup;
        try
        {
            SetStartupTask(enabled);
            _settings.ApplyStartup = enabled;
            _store.Save(_settings);
            AddHistory("Применение профиля при входе в Windows " + (enabled ? "включено" : "выключено"), "blue");
        }
        catch (Exception error)
        {
            _updatingUi = true;
            control.IsChecked = previous;
            _updatingUi = false;
            MessageBox.Show(this, error.Message, "Не удалось изменить запуск", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveAndLog(string message)
    {
        _store.Save(_settings);
        AddHistory(message, "blue");
        UpdateTray();
    }

    private void HideToTray()
    {
        if (_tray is null) { WindowState = WindowState.Minimized; return; }
        Hide();
        SetFooter("Приложение работает в системном трее");
    }

    private void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _realExit = true;
        if (_gameWasRunning) FinishGameProfile();
        _telemetryTimer.Stop();
        _themeTimer.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        foreach (var icon in _trayIcons.Values) icon.Dispose();
        _trayIcons.Clear();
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
        _telemetryTimer.Stop();
        _themeTimer.Stop();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        foreach (var icon in _trayIcons.Values) icon.Dispose();
        _trayIcons.Clear();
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
