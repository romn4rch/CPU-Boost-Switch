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
    // Названия — исходный текст для локализации; на экран выводятся через PresetName().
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

    private static readonly Color OsdGreen = Color.FromRgb(0x4D, 0xC4, 0x7C);
    private static readonly Color OsdBlue = Color.FromRgb(0x4B, 0x91, 0xFF);
    private static readonly Color OsdRed = Color.FromRgb(0xF0, 0x6D, 0x74);

    private readonly SettingsStore _store = new();
    private AppSettings _settings;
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
    private PowerExtras? _extras;
    private string? _powerStateError;
    private CpuTelemetry? _lastTelemetry;
    private string? _lastAutoKey;
    private bool? _lastPowerSource;
    private bool _thermalActive;
    private bool _manualBoostOverride;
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
    private readonly TaskCompletionSource _initializationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string[] _commandLineArgs;
    private string? _pendingPreset;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version is { } version ? version.ToString(3) : "—";

    /// <summary>Окно сразу уходит в трей: запуск при входе в Windows или «Запускать свёрнутым».</summary>
    internal bool StartsHidden { get; }

    public MainWindow(string[] commandLineArgs)
    {
        InitializeComponent();
        _commandLineArgs = commandLineArgs;
        _settings = _store.Load();
        // Язык применяем до первого показа окна: тексты из XAML запоминаются как исходные.
        Loc.SetLanguage(_settings.Language);
        Loc.TranslateTree(this);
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
            var text = Loc.Msg(warning);
            AddHistory(text, "yellow");
            SetFooterWarning(text);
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
            catch (Exception error) { SetFooter(L("Автозапуск: {0}", Loc.Msg(error.Message)), true); }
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

        _initializationCompleted.TrySetResult();
        if (CommandLineCommand.TryParse(_commandLineArgs, out var command) && command.HasCommand)
            Environment.ExitCode = await ExecuteCommandAsync(_commandLineArgs);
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
        UpdateMonitoringCharts();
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
            BuildTrayMenu();
            _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Dispatcher.Invoke(ShowWindow); };
        }
        catch (Exception error)
        {
            _lastError = true;
            SetFooter(L("Системный трей недоступен: {0}", Loc.Msg(error.Message)), true);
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
            : (_settings.AutoPower || _settings.GameEnabled || _settings.FullscreenAuto || _settings.ThermalEnabled || _settings.ApplyStartup) ? "auto"
            : _modes is { } modes && (modes.Ac != 0 || modes.Dc != 0) ? "on" : "off";
        _tray.Icon = LoadTrayIcon(state);
        var caption = state switch
        {
            "error" => L("Ошибка или температурная защита"),
            "auto" => L("Автоматический режим"),
            "on" => L("CPU Boost включён"),
            _ => L("CPU Boost выключен"),
        };
        var text = "CPU Boost Switch — " + caption;
        _tray.Text = text.Length > 120 ? text[..120] : text;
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

    // ---------- Состояние питания ----------

    /// <summary>Читает схему, режимы и дополнительные параметры в фоне, затем обновляет интерфейс.</summary>
    private async Task RefreshPowerStateAsync()
    {
        try
        {
            var (scheme, modes, extras) = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                return (activeScheme, PowerControl.ReadModes(activeScheme.Guid), PowerControl.ReadExtras(activeScheme.Guid));
            });
            _scheme = scheme;
            _modes = modes;
            _extras = extras;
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
            SetFooter(L("Не удалось прочитать CPU Boost: {0}", Loc.Msg(error.Message)), true);
        }
    }

    private string SchemeDisplayName => _scheme is null ? L("Не определяется") : Loc.Msg(_scheme.Name);

    /// <summary>Перерисовывает карточку состояния по уже известным данным.</summary>
    private void UpdatePowerStateUi()
    {
        if (_powerStateError is not null)
        {
            SchemeValue.Text = L("Не удалось определить");
            BoostStateText.Text = L("Состояние недоступно");
            BoostStateText.Foreground = (Brush)Resources["BadBrush"];
            BoostStateDescription.Text = Loc.Msg(_powerStateError);
            return;
        }
        if (_scheme is null || _modes is null) return;

        SchemeValue.Text = SchemeDisplayName;
        var (ac, dc) = _modes.Value;
        BoostStateText.Text = ac == 0 && dc == 0 ? L("CPU Boost выключен")
            : ac != 0 && dc != 0 ? L("CPU Boost включён")
            : L("CPU Boost частично включён");
        BoostStateText.Foreground = (Brush)Resources[ac == 0 && dc == 0 ? "MutedBrush" : ac != 0 && dc != 0 ? "GoodBrush" : "WarnBrush"];
        // Точное значение PERFBOOSTMODE в скобках: 0 — выкл., 1 — вкл., 2 — агрессивный и т. д.
        BoostStateDescription.Text = L("От сети: {0} ({1})   ·   От батареи: {2} ({3})", ModeDescription(ac), ac, ModeDescription(dc), dc);
        _updatingUi = true;
        try
        {
            BoostToggle.IsChecked = ac != 0 || dc != 0;
            AcPowerText.Text = ac == 0 ? L("CPU Boost: выключен") : L("CPU Boost: включён");
            DcPowerText.Text = dc == 0 ? L("CPU Boost: выключен") : L("CPU Boost: включён");
            AcPowerText.Foreground = (Brush)Resources[ac == 0 ? "BadBrush" : "GoodBrush"];
            DcPowerText.Foreground = (Brush)Resources[dc == 0 ? "BadBrush" : "GoodBrush"];
            SelectPreset(_modes.Value);
        }
        finally { _updatingUi = false; }
        UpdatePowerMonitorValues();
        NoteModesForChart();
    }

    private static string ModeDescription(int mode) => mode switch
    {
        0 => L("Выключен"),
        1 => L("Включён"),
        2 => L("Агрессивный"),
        3 => L("Эффективный"),
        4 => L("Эффективный агрессивный"),
        5 => L("Агрессивный, гарантированная частота"),
        6 => L("Эффективный агрессивный, гарантированная частота"),
        _ => L("Режим {0}", mode),
    };

    private void SelectPreset((int Ac, int Dc) modes)
    {
        var selected = new[] { "eco", "balance", "max" }
            .FirstOrDefault(key => _settings.GetBoostModes(key) == modes) ?? "";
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
    /// <param name="extras">Макс. состояние процессора и политика охлаждения; null-поля не меняются.</param>
    private async Task<bool> ApplyModesAsync(int ac, int dc, string description, string? preset = null, bool thermalAction = false, bool quiet = false, PowerExtras? extras = null)
    {
        if (_applyBusy)
        {
            SetFooter(L("Подождите, применяются настройки…"));
            return false;
        }
        _applyBusy = true;
        SetFooter(L("Применение настроек…"));
        try
        {
            var (scheme, current, currentExtras) = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                return (activeScheme, PowerControl.ReadModes(activeScheme.Guid), PowerControl.ReadExtras(activeScheme.Guid));
            });
            _scheme = scheme;
            _modes = current;
            _extras = currentExtras;
            if (!thermalAction && !IsTemperatureAllowed(ac, dc))
            {
                SetFooter(L("Boost не включён: проверьте температуру процессора."), true);
                if (!quiet) Notify(L("CPU Boost не включён"), L("Температура выше установленного предела."), WinForms.ToolTipIcon.Warning);
                return false;
            }

            var writeExtras = extras is { IsEmpty: false };
            if (current != (ac, dc) || writeExtras)
            {
                if (!_settings.Backup.TryGetValue(scheme.Guid, out var backup))
                {
                    backup = new PowerSnapshot
                    {
                        Name = scheme.Name, Ac = current.Ac, Dc = current.Dc,
                        SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                    };
                    backup.SetExtras(currentExtras);
                    _settings.Backup[scheme.Guid] = backup;
                    _store.Save(_settings);
                }
                else if (writeExtras && backup.Extras.IsEmpty)
                {
                    // Резервная копия из 3.1 без доп. параметров: дописываем исходные значения до первого изменения.
                    backup.SetExtras(currentExtras);
                    _store.Save(_settings);
                }
            }

            var (verified, warning, newExtras) = await Task.Run(() =>
            {
                if (current != (ac, dc)) PowerControl.ApplyModes(scheme.Guid, ac, dc);
                var extrasWarning = writeExtras ? PowerControl.WriteExtras(scheme.Guid, extras!) : null;
                return (PowerControl.ReadModes(scheme.Guid), extrasWarning, PowerControl.ReadExtras(scheme.Guid));
            });
            if (verified != (ac, dc)) throw new InvalidOperationException(L("Повторная проверка не подтвердила выбранные значения."));
            _modes = verified;
            _extras = newExtras;
            _powerStateError = null;
            if (preset is not null) _settings.LastPreset = preset;
            _store.Save(_settings);
            AddHistory(description, "green");
            ReportExtrasWarning(warning);
            SetFooter(L("Настройки успешно применены"));
            UpdatePowerStateUi();
            if (!quiet) Notify("CPU Boost Switch", description);
            return true;
        }
        catch (Exception error)
        {
            var message = Loc.Msg(error.Message);
            SetFooter(L("Изменение не подтверждено: {0}", message), true);
            if (!quiet) Notify(L("Ошибка CPU Boost"), message, WinForms.ToolTipIcon.Error);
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
        var modes = _settings.GetBoostModes(name);
        _manualBoostOverride = false;
        _pendingPreset = null;
        if (_gameWasRunning || _settings.GameOverride is not null || _thermalActive)
        {
            _settings.LastPreset = name;
            if (name != "eco") _settings.LastBoostPreset = name;
            _pendingPreset = name;
            _store.Save(_settings);
            AddHistory(L("Профиль «{0}» сохранён и применится после завершения переопределения", PresetName(name)), "blue");
            return true;
        }
        var applied = await ApplyModesAsync(modes.Ac, modes.Dc,
            description ?? L("Выбран режим «{0}»", PresetName(name)), name, quiet: quiet, extras: PresetExtras(name));
        if (applied && name != "eco" && _settings.LastBoostPreset != name)
        {
            // Запоминаем для «Boost вкл/выкл»: повторное нажатие вернёт именно этот режим.
            _settings.LastBoostPreset = name;
            _store.Save(_settings);
        }
        return applied;
    }

    internal async Task<int> ExecuteCommandAsync(string[] arguments)
    {
        await _initializationCompleted.Task;
        if (!CommandLineCommand.TryParse(arguments, out var command)) return 1;
        if (!command.HasCommand) return 0;

        if (command.Profile is { } profile)
        {
            AddHistory(L("Команда: профиль «{0}»", PresetName(profile)), "blue");
            if (!await ApplyPresetAsync(profile, L("Применён профиль «{0}» из командной строки", PresetName(profile)), quiet: true))
                return 2;
        }

        if (command.BoostAc is not null || command.BoostDc is not null)
        {
            if (_modes is null) await RefreshPowerStateAsync();
            if (_modes is not { } current) return 2;
            var ac = command.BoostAc ?? current.Ac;
            var dc = command.BoostDc ?? current.Dc;
            AddHistory(L("Команда: режим Boost AC {0}, DC {1}", ac, dc), "blue");
            if (!await ApplyModesAsync(ac, dc, L("Применён режим Boost из командной строки ({0}/{1})", ac, dc), quiet: true))
                return 2;
            _manualBoostOverride = true;
            _pendingPreset = null;
        }
        return 0;
    }

    private async Task TogglePowerSideAsync(bool acSide)
    {
        if (_modes is null) { await RefreshPowerStateAsync(); if (_modes is null) return; }
        var current = _modes.Value;
        var ac = acSide ? (current.Ac == 0 ? 2 : 0) : current.Ac;
        var dc = acSide ? current.Dc : (current.Dc == 0 ? 2 : 0);
        var enabled = (acSide ? ac : dc) != 0;
        var description = (acSide, enabled) switch
        {
            (true, true) => L("CPU Boost включён от сети"),
            (true, false) => L("CPU Boost выключен от сети"),
            (false, true) => L("CPU Boost включён от батареи"),
            _ => L("CPU Boost выключен от батареи"),
        };
        await ApplyModesAsync(ac, dc, description);
    }

    private async Task RestoreWindowsSettingsAsync()
    {
        if (_scheme is null || !_settings.Backup.TryGetValue(_scheme.Guid, out var snapshot))
        {
            MessageBox.Show(this, L("Для текущей схемы ещё нет сохранённых исходных значений."), L("Нет резервной копии"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var name = Loc.Msg(snapshot.Name);
        var answer = MessageBox.Show(this,
            L("Вернуть исходные значения для схемы «{0}», сохранённые до первого изменения?", name) + "\n\n" +
            L("Восстанавливаются режим CPU Boost, а также максимальное состояние процессора и политика охлаждения, если они менялись."),
            L("Восстановить настройки Windows"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
            await ApplyModesAsync(snapshot.Ac, snapshot.Dc, L("Восстановлены исходные настройки схемы «{0}»", name), extras: snapshot.Extras);
    }

    // ---------- Мониторинг и автоматизация ----------

    private static string SensorLabel(string? source) => source switch
    {
        null => L("Нет данных"),
        "ACPI" => L("ACPI (приблизительно)"),
        _ => "LibreHardwareMonitor · " + source,
    };

    private static string PowerSourceText(bool? onAc, string unknown) => onAc switch
    {
        true => L("От сети"),
        false => L("От батареи"),
        _ => unknown,
    };

    private async Task RefreshTelemetryAsync()
    {
        if (_telemetryBusy) return;
        _telemetryBusy = true;
        try
        {
            TelemetryService.CollectPackagePower = IsVisible && WindowState != WindowState.Minimized;
            var telemetry = await TelemetryService.ReadAsync();
            _lastTelemetry = telemetry;
            ShowTelemetry(telemetry);
            RecordTelemetry(telemetry);
            await CheckAutomationAsync(telemetry);
            UpdateTray();
        }
        catch (Exception error)
        {
            SetFooter(L("Мониторинг: {0}", Loc.Msg(error.Message)), true);
        }
        finally { _telemetryBusy = false; }
    }

    /// <summary>Выводит показания на главную страницу и в карточки мониторинга.</summary>
    private void ShowTelemetry(CpuTelemetry telemetry)
    {
        LoadValue.Text = telemetry.Load is { } load ? $"{load:0}%" : "—";
        LoadBar.Value = telemetry.Load ?? 0;
        FrequencyValue.Text = telemetry.FrequencyMhz is { } mhz
            ? (mhz / 1000d).ToString("0.0#", CultureInfo.CurrentCulture) + " " + L("ГГц")
            : "—";
        TemperatureValue.Text = telemetry.TemperatureC is { } temp ? $"{temp:0} °C" : L("Недоступна");
        PowerValue.Text = PowerSourceText(telemetry.OnAc, "—");
        SetMonitorValue("Загрузка процессора", telemetry.Load is { } loadValue ? $"{loadValue:0}%" : "—");
        SetMonitorValue("Датчик температуры", SensorLabel(telemetry.TemperatureSource));
        SetMonitorValue("Источник питания", PowerSourceText(telemetry.OnAc, L("Не определяется")));
        SetMonitorValue("Активная схема", SchemeDisplayName);
        SetMonitorValue("Мощность пакета процессора",
            telemetry.PackagePowerW is { } power ? L("{0:0.0} Вт", power) : L("н/д"));
        var stats = _telemetryHistory.Frequency;
        var possibleThrottling = telemetry.TemperatureC is { } currentTemperature
                                 && telemetry.FrequencyMhz is { } currentFrequency
                                 && stats.Count > 0
            ? currentTemperature >= (telemetry.TjMaxC ?? 100) - 5 && currentFrequency < stats.Average
                ? L("Возможен троттлинг")
                : L("Не обнаружен")
            : L("н/д");
        SetMonitorValue("Возможный троттлинг", possibleThrottling);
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
                var message = telemetry.OnAc.Value ? L("Подключено зарядное устройство") : L("Отключено зарядное устройство");
                AddHistory(message, "blue");
                Notify(L("Источник питания изменён"), message);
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
                SetFooterWarning(L("Температурная защита не работает: датчик температуры недоступен"));
            }
        }
        else if (_thermalActive && DateTime.UtcNow >= _nextThermalRestoreAttempt)
        {
            await RestoreThermalOverridesAsync();
        }

        // Игры из списка, полноэкранные приложения и задержка возврата — см. MainWindow.Automation.cs.
        await CheckBoostSourcesAsync();

        if (!_gameWasRunning && !_thermalActive && !_manualBoostOverride
            && _settings.AutoPower && telemetry.OnAc is { } onAc && _scheme is not null && !_applyBusy)
        {
            var preset = onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile;
            var key = $"{onAc}:{_scheme.Guid}";
            var desired = _settings.GetBoostModes(preset);
            if (_lastAutoKey != key && _modes != (desired.Ac, desired.Dc))
            {
                var description = onAc
                    ? L("Профиль «{0}» применён при подключении зарядки", PresetName(preset))
                    : L("Профиль «{0}» применён при переходе на батарею", PresetName(preset));
                if (await ApplyModesAsync(desired.Ac, desired.Dc, description, preset, extras: PresetExtras(preset)))
                    _lastAutoKey = key;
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
                if (await ApplyModesAsync(0, 0, L("Boost выключен: температура достигла {0:0} °C", temperature), thermalAction: true))
                {
                    SetFooter(L("Защита: Boost выключен при {0:0} °C, вернётся при {1} °C", temperature, FormatLimit(_settings.ThermalRestore)), true);
                    Notify(L("CPU Boost автоматически выключен"),
                        L("Температура процессора достигла {0:0} °C. Boost вернётся после остывания до {1} °C.", temperature, FormatLimit(_settings.ThermalRestore)),
                        WinForms.ToolTipIcon.Warning);
                }
                else
                {
                    _settings.ThermalOverrides.Remove(scheme.Guid);
                    _thermalActive = _settings.ThermalOverrides.Count > 0;
                    _store.Save(_settings);
                }
            }
        }
        else if (temperature <= _settings.ThermalRestore && _thermalActive && DateTime.UtcNow >= _nextThermalRestoreAttempt)
        {
            // Гистерезис: Boost возвращается только после остывания до порога возврата.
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
                AddHistory(L("Температура снизилась: восстановлен CPU Boost ({0})", Loc.Msg(snapshot.Name)), "green");
            }
            catch (Exception error)
            {
                failed = true;
                SetFooter(L("Не удалось восстановить режим после охлаждения: {0}", Loc.Msg(error.Message)), true);
            }
        }
        _nextThermalRestoreAttempt = failed ? DateTime.UtcNow + RetryDelay : DateTime.MinValue;
        _thermalActive = _settings.ThermalOverrides.Count > 0;
        _store.Save(_settings);
        await RefreshPowerStateAsync();
        if (_pendingPreset is { } pending && !_thermalActive && !_gameWasRunning
            && !_manualBoostOverride && _settings.GameOverride is null)
        {
            _pendingPreset = null;
            await ApplyPresetAsync(pending);
        }
    }

    private async Task ApplyStartupProfileAsync()
    {
        try
        {
            var state = await Task.Run(() =>
            {
                var activeScheme = PowerControl.GetActiveScheme();
                var modes = PowerControl.ReadModes(activeScheme.Guid);
                var extras = PowerControl.ReadExtras(activeScheme.Guid);
                var wmi = TelemetryService.ReadWmi();
                return (Scheme: activeScheme, Current: modes, Extras: extras, Wmi: wmi, OnAc: TelemetryService.ReadOnAc());
            });
            var scheme = state.Scheme;
            var current = state.Current;
            _lastTelemetry = new CpuTelemetry(null, state.Wmi.FrequencyMhz, state.Wmi.TemperatureC, state.OnAc);

            var presetKey = _settings.AutoPower && state.OnAc is { } onAc
                ? (onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile)
                : _settings.LastPreset;
            var tooHot = state.Wmi.TemperatureC is { } temperature && _settings.ThermalEnabled && temperature >= _settings.ThermalLimit;
            var presetModes = _settings.GetBoostModes(presetKey);
            var desired = tooHot ? (Ac: 0, Dc: 0) : presetModes;
            var presetExtras = tooHot ? PowerExtras.None : PresetExtras(presetKey);

            if (tooHot && current != (0, 0))
            {
                _settings.ThermalOverrides[scheme.Guid] = new PowerSnapshot
                {
                    Name = scheme.Name, Ac = presetModes.Ac, Dc = presetModes.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                _thermalActive = true;
            }
            if (current != desired || !presetExtras.IsEmpty)
            {
                if (!_settings.Backup.ContainsKey(scheme.Guid))
                {
                    var backup = new PowerSnapshot { Name = scheme.Name, Ac = current.Ac, Dc = current.Dc, SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture) };
                    backup.SetExtras(state.Extras);
                    _settings.Backup[scheme.Guid] = backup;
                }
                var warning = await Task.Run(() =>
                {
                    if (current != desired) PowerControl.ApplyModes(scheme.Guid, desired.Ac, desired.Dc);
                    return PowerControl.WriteExtras(scheme.Guid, presetExtras);
                });
                ReportExtrasWarning(warning);
                if (current != desired)
                {
                    _settings.LastPreset = presetKey;
                    _settings.AddEvent(tooHot
                            ? L("При входе в Windows Boost выключен: температура выше порога")
                            : L("При входе в Windows применён профиль «{0}»", PresetName(presetKey)),
                        tooHot ? "yellow" : "green");
                }
            }
            _store.Save(_settings);
            await RefreshPowerStateAsync();
            RefreshEvents();
        }
        catch (Exception error)
        {
            SetFooter(L("Профиль при входе не применён: {0}", Loc.Msg(error.Message)), true);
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
            AddHistory(L("Доступна новая версия {0}", info.Version), "blue");
            Notify(L("Доступно обновление"), L("CPU Boost Switch {0}. Откройте «О программе», чтобы обновиться.", info.Version));
            if (_activePage == "about") NavigateTo("about");
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Update check", error);
        }
    }

    private static string CopyKindText() => UpdateService.IsInstalledCopy()
        ? L("Установленная копия: обновление через установщик.")
        : L("Портативная копия: exe будет заменён новой версией.");

    private async Task CheckForUpdatesAsync(TextBlock status, Button check, Button apply)
    {
        check.IsEnabled = false;
        status.Text = L("Проверка обновлений…");
        try
        {
            var info = await UpdateService.CheckAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            _store.Save(_settings);
            _pendingUpdate = info;
            if (info is null)
            {
                status.Text = L("Установлена последняя версия ({0}).", AppVersion);
                apply.Visibility = Visibility.Collapsed;
            }
            else
            {
                status.Text = L("Доступна версия {0}.", info.Version) + " " + CopyKindText();
                apply.Content = L("Обновить до {0}", info.Version);
                apply.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error)
        {
            status.Text = L("Не удалось проверить обновления: {0}", Loc.Msg(error.Message));
        }
        finally { check.IsEnabled = true; }
    }

    private async Task ApplyUpdateAsync(TextBlock status, Button apply)
    {
        if (_pendingUpdate is not { } info || _updateBusy) return;
        var installed = UpdateService.IsInstalledCopy();
        var answer = MessageBox.Show(this,
            L("Скачать и установить CPU Boost Switch {0}?", info.Version) + "\n\n" +
            (installed
                ? L("Программа закроется, обновится через установщик и запустится снова.")
                : L("Портативный exe будет заменён новой версией, после чего программа перезапустится.")),
            L("Обновление"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _updateBusy = true;
        apply.IsEnabled = false;
        status.Text = L("Загрузка обновления…");
        try
        {
            var file = await UpdateService.DownloadVerifiedAsync(info, installed);
            status.Text = L("Контрольная сумма SHA-256 совпала. Установка…");
            AddHistory(L("Обновление до {0}: файл загружен и проверен (SHA-256)", info.Version), "green");
            UpdateService.ScheduleApply(file, installed);
            ExitApplication();
        }
        catch (Exception error)
        {
            var message = Loc.Msg(error.Message);
            status.Text = L("Обновление не выполнено: {0}", message);
            AddHistory(L("Обновление не выполнено: {0}", message), "red");
            if (MessageBox.Show(this, L("Открыть страницу релиза, чтобы скачать обновление вручную?"), L("Обновление"),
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
            ?? throw new InvalidOperationException(L("Не удалось определить путь к приложению."));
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
    <Description>CPU Boost Switch: applies the CPU Boost profile at sign-in.</Description>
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
            if (throwOnError) throw new TimeoutException(L("Планировщик заданий не ответил вовремя."));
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
        PageTitle.Text = PageTitleFor(page);
        UpdateNavigation(page);
        if (page != "settings") _gameListPanel = null;
        ReleaseMonitoringPage();
        _monitorValues.Clear();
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
                AddPageHeading(body, L("Готовые режимы"), L("Выберите, как процессор будет работать от сети и батареи."));
                foreach (var key in new[] { "eco", "balance", "max" })
                {
                    var name = PresetName(key);
                    var button = new Button { Style = (Style)FindResource("CardButton"), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    var row = new DockPanel();
                    var apply = new Button { Style = (Style)FindResource("FlatButton"), Content = L("Применить"), Tag = key, Margin = new Thickness(12, 0, 0, 0) };
                    apply.Click += async (_, _) => await ApplyPresetAsync((string)apply.Tag, L("Применён профиль «{0}»", name));
                    DockPanel.SetDock(apply, Dock.Right);
                    row.Children.Add(apply);
                    var description = key switch
                    {
                        "eco" => L("Boost выключен от сети и батареи."),
                        "balance" => L("Boost включён при работе от сети и выключен от батареи."),
                        _ => L("Boost включён для обоих источников питания."),
                    } + HotkeyHint(key);
                    row.Children.Add(Paragraph(name, 18, true, "TextBrush"));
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
        AddPageHeading(body, "CPU Boost Switch", L("Настройка режима усиления процессора Windows."));
        AddCard(body, Paragraph(L("Версия {0} · WPF · Windows 11 / Windows 10", AppVersion), 16, true, "TextBrush"));

        var updateCard = CardPanel(body, L("ОБНОВЛЕНИЯ"));
        var status = Paragraph(_pendingUpdate is { } pending
                ? L("Доступна версия {0}.", pending.Version) + " " + CopyKindText()
                : L("Новые версии загружаются из GitHub Releases и проверяются по SHA-256."),
            14, false, "MutedBrush", new Thickness(0, 0, 0, 10));
        updateCard.Children.Add(status);
        var buttons = new WrapPanel();
        var check = new Button { Content = L("Проверить обновления"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button
        {
            Content = _pendingUpdate is { } next ? L("Обновить до {0}", next.Version) : L("Обновить"),
            Style = (Style)FindResource("FlatButton"),
            Visibility = _pendingUpdate is null ? Visibility.Collapsed : Visibility.Visible,
        };
        check.Click += async (_, _) => await CheckForUpdatesAsync(status, check, apply);
        apply.Click += async (_, _) => await ApplyUpdateAsync(status, apply);
        buttons.Children.Add(check);
        buttons.Children.Add(apply);
        updateCard.Children.Add(buttons);
        var auto = MakeCheckBox(L("Проверять обновления при запуске (не чаще раза в 12 часов)"), _settings.CheckUpdates);
        auto.Margin = new Thickness(0, 10, 0, 0);
        auto.Checked += (_, _) => { _settings.CheckUpdates = true; _store.Save(_settings); };
        auto.Unchecked += (_, _) => { _settings.CheckUpdates = false; _store.Save(_settings); };
        updateCard.Children.Add(auto);

        BuildDiagnosticsCard(body);

        AddCard(body, Paragraph(L("Интерфейс построен на WPF. На Windows 11 окно получает скруглённые углы, а в тёмной теме — тёмный заголовок."), 14, false, "MutedBrush"));
    }

    private void BuildSettingsPage(StackPanel body)
    {
        AddPageHeading(body, L("Автоматизация и запуск"), L("Настройте поведение приложения под свой компьютер."));

        var powerCard = CardPanel(body, L("ПРОФИЛЬ ПИТАНИЯ"));
        var autoPower = MakeCheckBox(L("Автоматически менять профиль при подключении и отключении зарядки"), _settings.AutoPower);
        autoPower.Checked += (_, _) => { _settings.AutoPower = true; _lastAutoKey = null; SaveAndLog(L("Автоматический профиль по источнику питания включён")); };
        autoPower.Unchecked += (_, _) => { _settings.AutoPower = false; _lastAutoKey = null; SaveAndLog(L("Автоматический профиль по источнику питания выключен")); };
        powerCard.Children.Add(autoPower);
        powerCard.Children.Add(ProfileSelector(L("При подключении зарядки"), _settings.AutoAcProfile, value => { _settings.AutoAcProfile = value; _lastAutoKey = null; SaveAndLog(L("Обновлён профиль при подключении зарядки")); }));
        powerCard.Children.Add(ProfileSelector(L("При работе от батареи"), _settings.AutoDcProfile, value => { _settings.AutoDcProfile = value; _lastAutoKey = null; SaveAndLog(L("Обновлён профиль при работе от батареи")); }));

        BuildAdvancedPowerCard(body);
        BuildGameCard(body);
        BuildHotkeyCard(body);
        BuildOsdCard(body);
        BuildThermalCard(body);
        BuildSensorCard(body);

        var startCard = CardPanel(body, L("ЗАПУСК И УВЕДОМЛЕНИЯ"));
        var startup = MakeCheckBox(L("Запускать вместе с Windows и применять профиль (без запроса UAC)"), _settings.ApplyStartup);
        startup.Checked += async (_, _) => await ChangeStartupAsync(true, startup);
        startup.Unchecked += async (_, _) => await ChangeStartupAsync(false, startup);
        startCard.Children.Add(startup);
        var startMin = MakeCheckBox(L("Запускать свёрнутым в системный трей"), _settings.StartMinimized);
        startMin.Checked += (_, _) => { _settings.StartMinimized = true; _store.Save(_settings); };
        startMin.Unchecked += (_, _) => { _settings.StartMinimized = false; _store.Save(_settings); };
        startCard.Children.Add(startMin);
        var minToTray = MakeCheckBox(L("Сворачивать в трей при закрытии окна"), _settings.MinimizeToTray);
        minToTray.Checked += (_, _) => { _settings.MinimizeToTray = true; _store.Save(_settings); };
        minToTray.Unchecked += (_, _) => { _settings.MinimizeToTray = false; _store.Save(_settings); };
        startCard.Children.Add(minToTray);
        var notifications = MakeCheckBox(L("Показывать системные уведомления"), _settings.Notifications);
        notifications.Checked += (_, _) => { _settings.Notifications = true; _store.Save(_settings); };
        notifications.Unchecked += (_, _) => { _settings.Notifications = false; _store.Save(_settings); };
        startCard.Children.Add(notifications);

        var appearanceCard = CardPanel(body, L("ЯЗЫК И ВНЕШНИЙ ВИД"));
        BuildLanguageRow(appearanceCard);
        var themes = new[] { ("light", L("Светлая")), ("dark", L("Тёмная")), ("system", L("Как в Windows")) };
        appearanceCard.Children.Add(ChoiceRow(L("Цветовая тема"), themes, _settings.ThemeMode, mode =>
        {
            _settings.ThemeMode = mode;
            _store.Save(_settings);
            ApplyTheme();
        }, 220));
        var accentChoice = MakeCheckBox(L("Использовать системный акцент Windows"), _settings.UseWindowsAccent);
        accentChoice.Margin = new Thickness(0, 12, 0, 0);
        accentChoice.Checked += (_, _) => { _settings.UseWindowsAccent = true; _store.Save(_settings); ApplyTheme(); };
        accentChoice.Unchecked += (_, _) => { _settings.UseWindowsAccent = false; _store.Save(_settings); ApplyTheme(); };
        appearanceCard.Children.Add(accentChoice);

        BuildBackupCard(body);

        var powerSettings = new Button { Content = L("Открыть параметры питания Windows"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        powerSettings.Click += OpenPowerSettings_Click;
        body.Children.Add(powerSettings);
    }

    private void BuildSensorCard(StackPanel body)
    {
        var card = CardPanel(body, L("ДАТЧИКИ ТЕМПЕРАТУРЫ"));
        var sources = new[] { ("precise", L("Точные (LibreHardwareMonitor)")), ("acpi", L("Стандартные (ACPI)")) };
        card.Children.Add(ChoiceRow(L("Источник температуры"), sources, _settings.SensorSource, value =>
        {
            if (value == _settings.SensorSource) return;
            _settings.SensorSource = value;
            TelemetryService.PreferPreciseSensors = value == "precise";
            _store.Save(_settings);
            AddHistory(value == "precise" ? L("Источник температуры: точные датчики") : L("Источник температуры: ACPI"), "blue");
        }, 260));

        var installed = SensorService.IsPawnIoInstalled();
        var status = Paragraph(installed
                ? L("Драйвер PawnIO установлен: используются точные датчики (CPU Package у Intel, Tctl/Tdie у AMD).")
                : L("Драйвер PawnIO не установлен — температура берётся из ACPI и может отличаться от реальной."),
            12, false, "MutedBrush", new Thickness(0, 10, 0, 8));
        card.Children.Add(status);
        var install = new Button
        {
            Content = L("Установить драйвер PawnIO"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = installed ? Visibility.Collapsed : Visibility.Visible,
        };
        install.Click += async (_, _) => await InstallPawnIoAsync(install, status);
        card.Children.Add(install);
        card.Children.Add(Paragraph(
            L("PawnIO — подписанный драйвер от namazso, ставится отдельно через winget (пакет namazso.PawnIO). Без него программа работает с ACPI."),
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
                status.Text = L("Установка PawnIO через winget… Это может занять до минуты.");
                result = await SensorService.InstallPawnIoAsync();
            }

            if (result == PawnIoInstallResult.Installed)
            {
                var (temperature, sensor) = await Task.Run(() => SensorService.ReadCpuTemperature());
                if (temperature is not null)
                {
                    status.Text = L("PawnIO установлен. Датчик: {0}, {1:0} °C.", sensor, temperature);
                    button.Visibility = Visibility.Collapsed;
                    AddHistory(L("Установлен драйвер PawnIO: точные датчики ({0})", sensor), "green");
                }
                else
                {
                    status.Text = L("PawnIO установлен, но датчики пока не читаются. Перезапустите программу.");
                    AddHistory(L("Установлен драйвер PawnIO"), "green");
                }
            }
            else
            {
                status.Text = L("winget недоступен или установка не удалась — открыта официальная страница PawnIO. После установки нажмите кнопку ещё раз.");
                AddHistory(L("PawnIO: winget не сработал, открыта страница загрузки"), "yellow");
            }
        }
        catch (Exception error)
        {
            status.Text = L("Не удалось установить PawnIO: {0}", Loc.Msg(error.Message));
            App.WriteCrashLog("PawnIO", error);
        }
        finally { button.IsEnabled = true; }
    }

    private void BuildHistoryPage(StackPanel body)
    {
        AddPageHeading(body, L("Журнал событий"), L("Изменения профилей, состояния питания и автоматизации."));
        var clear = new Button { Content = L("Очистить журнал"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 10) };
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
        // Текст флажка переносится на новую строку, а не обрезается на узком окне и длинных переводах.
        var content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        return new CheckBox { Content = content, IsChecked = value, Style = (Style)FindResource("CheckBoxStyle") };
    }

    private UIElement ProfileSelector(string label, string value, Action<string> change)
    {
        var options = Presets.Keys.Select(key => (key, PresetName(key))).ToArray();
        return ChoiceRow(label, options, value, change);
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
            AddHistory(enabled ? L("Применение профиля при входе в Windows включено") : L("Применение профиля при входе в Windows выключено"), "blue");
        }
        catch (Exception error)
        {
            _updatingUi = true;
            try { control.IsChecked = previous; }
            finally { _updatingUi = false; }
            MessageBox.Show(this, Loc.Msg(error.Message), L("Не удалось изменить запуск"), MessageBoxButton.OK, MessageBoxImage.Error);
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
        SetFooter(L("Приложение работает в системном трее"));
    }

    private void ShowWindow()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        UpdateMonitoringCharts();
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
            BoostToggle.IsChecked.Value ? L("CPU Boost включён для сети и батареи") : L("CPU Boost выключен для сети и батареи"));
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
        catch (Exception error) { MessageBox.Show(this, Loc.Msg(error.Message), L("Не удалось открыть параметры"), MessageBoxButton.OK, MessageBoxImage.Error); }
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
