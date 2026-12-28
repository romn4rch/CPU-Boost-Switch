using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace CPUBoostSwitch;

/// <summary>Горячие клавиши и OSD, экспорт и импорт настроек, диагностика, общий выпадающий список.</summary>
public partial class MainWindow
{
    private const int HotkeyBaseId = 0xB001;

    private static readonly string[] HotkeyActionKeys = { "eco", "balance", "max", "toggle", "cycle" };

    /// <summary>Порядок профилей для «по кругу».</summary>
    private static readonly string[] CycleOrder = { "eco", "balance", "max" };

    /// <summary>Действие → локализованный текст ошибки последней регистрации (null — успешно).</summary>
    private readonly Dictionary<string, string?> _hotkeyErrors = new();

    private static string HotkeyLabel(string action) => action switch
    {
        "toggle" => L("Boost вкл/выкл"),
        // «Экономия → Баланс → Максимум → …» из уже переведённых названий профилей.
        "cycle" => string.Join(" → ", CycleOrder.Select(PresetName)) + " → …",
        _ => PresetName(action),
    };

    private static (string Key, string Name)[] OsdCorners() => new[]
    {
        ("top-left", L("Слева сверху")),
        ("top-right", L("Справа сверху")),
        ("bottom-left", L("Слева снизу")),
        ("bottom-right", L("Справа снизу")),
    };

    /// <summary>
    /// Строка «подпись — выпадающий список». Подпись занимает оставшуюся ширину и переносится,
    /// поэтому длинные переводы не обрезаются и не заезжают под список.
    /// </summary>
    private UIElement ChoiceRow(string label, (string Key, string Name)[] options, string selected, Action<string> change, double width = 180)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var combo = new ComboBox { Width = width, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, name) in options) combo.Items.Add(new ComboBoxItem { Content = name, Tag = key });
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selected));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string key }) change(key);
        };
        DockPanel.SetDock(combo, Dock.Right);
        row.Children.Add(combo);
        var caption = Paragraph(label, 14, false, "MutedBrush");
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        return row;
    }

    // ---------- OSD ----------

    private void ShowOsd(string title, string text, Color accent)
    {
        if (!_settings.OsdEnabled) return;
        try
        {
            _osd ??= new OsdWindow();
            _osd.ShowMessage(title, text, accent, _settings.OsdCorner, _settings.OsdDuration);
        }
        catch (Exception error) { App.WriteCrashLog("OSD", error); }
    }

    // ---------- Горячие клавиши ----------

    private void RegisterHotkeys(bool logFailures = true)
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
        _hotkeyErrors.Clear();
        if (!_settings.HotkeysEnabled) return;

        var failures = new List<string>();
        for (var index = 0; index < HotkeyActionKeys.Length; index++)
        {
            var action = HotkeyActionKeys[index];
            if (!_settings.Hotkeys.TryGetValue(action, out var text) || string.IsNullOrWhiteSpace(text)) continue;
            string? error;
            if (HotkeyGesture.TryParse(text, out var gesture))
            {
                var raw = _hotkeys.Register(HotkeyBaseId + index, gesture, () => RunHotkeyAction(action));
                error = raw is null ? null : Loc.Msg(raw);
            }
            else
            {
                error = L("{0} не распознана", text);
            }
            _hotkeyErrors[action] = error;
            if (error is not null) failures.Add(error);
        }

        // Конфликт одной комбинации не мешает работе остальных.
        if (!logFailures) return;
        foreach (var failure in failures) AddHistory(L("Горячая клавиша {0}", failure), "yellow");
        if (failures.Count > 0) SetFooterWarning(L("Часть горячих клавиш занята другими программами — подробности в журнале"));
    }

    private void RunHotkeyAction(string action)
    {
        switch (action)
        {
            case "toggle": _ = HotkeyToggleAsync(); break;
            case "cycle": _ = HotkeyCycleAsync(); break;
            default: _ = HotkeyPresetAsync(action); break;
        }
    }

    private async Task HotkeyPresetAsync(string preset)
    {
        var name = PresetName(preset);
        var applied = await ApplyPresetAsync(preset, L("Горячая клавиша: режим «{0}»", name), quiet: true);
        if (applied && _modes is { } modes)
            ShowOsd(L("CPU Boost: {0}", name), L("От сети: {0} · От батареи: {1}", ModeDescription(modes.Ac), ModeDescription(modes.Dc)),
                preset == "eco" ? OsdBlue : OsdGreen);
        else
            ShowOsd(L("CPU Boost: режим не применён"), FooterStatus.Text, OsdRed);
    }

    /// <summary>Boost выкл ↔ последний режим с Boost («Баланс» или «Максимум»).</summary>
    private async Task HotkeyToggleAsync()
    {
        if (_modes is null) await RefreshPowerStateAsync();
        var boostOff = _modes is { } modes && modes.Ac == 0 && modes.Dc == 0;
        await HotkeyPresetAsync(boostOff ? _settings.LastBoostPreset : "eco");
    }

    /// <summary>
    /// Экономия → Баланс → Максимум → Экономия. Текущий профиль определяется по фактическим
    /// режимам; если они не совпадают ни с одним профилем (игра, --boost) — по последнему выбранному.
    /// Профиль с теми же значениями, что сейчас, пропускается, чтобы нажатие всегда что-то меняло.
    /// </summary>
    private async Task HotkeyCycleAsync()
    {
        if (_modes is null) await RefreshPowerStateAsync();
        var current = (_modes is { } modes ? PresetKeyFor(modes) : null) ?? _settings.LastPreset;
        var index = Array.IndexOf(CycleOrder, current);
        var next = CycleOrder[(index + 1) % CycleOrder.Length];
        if (_modes is { } now)
        {
            for (var step = 1; step < CycleOrder.Length; step++)
            {
                var candidate = CycleOrder[(index + step + CycleOrder.Length) % CycleOrder.Length];
                var preset = Presets[candidate];
                if ((preset.Ac, preset.Dc) != now) { next = candidate; break; }
            }
        }
        await HotkeyPresetAsync(next);
    }

    private string HotkeyText(string action) =>
        _settings.Hotkeys.TryGetValue(action, out var text) && !string.IsNullOrWhiteSpace(text) ? text : "";

    /// <summary>Подсказка для карточек профилей: « Горячая клавиша: Ctrl+Alt+1.» или пустая строка.</summary>
    private string HotkeyHint(string action)
    {
        var text = HotkeyText(action);
        return _settings.HotkeysEnabled && text.Length > 0 ? " " + L("Горячая клавиша: {0}.", text) : "";
    }

    private void BuildHotkeyCard(StackPanel body)
    {
        var card = CardPanel(body, L("ГОРЯЧИЕ КЛАВИШИ"));
        var enabled = MakeCheckBox(L("Глобальные горячие клавиши (работают и в играх)"), _settings.HotkeysEnabled);
        enabled.Checked += (_, _) =>
        {
            _settings.HotkeysEnabled = true;
            _store.Save(_settings);
            AddHistory(L("Горячие клавиши включены"), "blue");
            RegisterHotkeys();
            NavigateTo("settings");
        };
        enabled.Unchecked += (_, _) =>
        {
            _settings.HotkeysEnabled = false;
            _store.Save(_settings);
            _hotkeys?.UnregisterAll();
            _hotkeyErrors.Clear();
            AddHistory(L("Горячие клавиши выключены"), "blue");
        };
        card.Children.Add(enabled);
        card.Children.Add(Paragraph(
            L("Нажмите на поле и затем нужное сочетание с Ctrl, Alt или Win. Backspace — отключить клавишу, Esc — отмена. «Boost вкл/выкл» возвращает последний режим с Boost."),
            12, false, "MutedBrush", new Thickness(0, 6, 0, 0)));
        foreach (var action in HotkeyActionKeys) card.Children.Add(HotkeyRow(action));

        var reset = new Button
        {
            Content = L("Сбросить по умолчанию"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            _settings.Hotkeys = new Dictionary<string, string>(AppSettings.DefaultHotkeys);
            _store.Save(_settings);
            AddHistory(L("Горячие клавиши сброшены по умолчанию"), "blue");
            RegisterHotkeys();
            NavigateTo("settings");
        };
        card.Children.Add(reset);
    }

    private UIElement HotkeyRow(string action)
    {
        var label = HotkeyLabel(action);
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var row = new DockPanel();
        var box = new TextBox
        {
            Width = 190,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Padding = new Thickness(8),
            Margin = new Thickness(10, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Text = HotkeyDisplay(action),
            ToolTip = L("Нажмите и введите сочетание. Backspace — отключить, Esc — отмена."),
        };
        DockPanel.SetDock(box, Dock.Right);
        row.Children.Add(box);
        var caption = Paragraph(label, 14, false, "MutedBrush");
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        panel.Children.Add(row);

        var status = Paragraph("", 12, false, "BadBrush", new Thickness(0, 4, 0, 0));
        status.HorizontalAlignment = HorizontalAlignment.Right;
        status.TextAlignment = TextAlignment.Right;
        panel.Children.Add(status);

        void ShowStatus(string? message, bool error)
        {
            status.Text = message ?? "";
            status.SetResourceReference(TextBlock.ForegroundProperty, error ? "BadBrush" : "GoodBrush");
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowStatus(_hotkeyErrors.TryGetValue(action, out var initial) ? initial : null, true);

        // Пока поле в фокусе, глобальные клавиши сняты: иначе Windows перехватит сочетание раньше поля.
        box.GotKeyboardFocus += (_, _) =>
        {
            _hotkeys?.UnregisterAll();
            box.Text = L("Нажмите сочетание…");
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            box.Text = HotkeyDisplay(action);
            RegisterHotkeys(false);
            if (_hotkeyErrors.TryGetValue(action, out var error) && error is not null) ShowStatus(error, true);
        };
        box.PreviewKeyDown += (_, keyEvent) =>
        {
            keyEvent.Handled = true;
            var key = keyEvent.Key switch
            {
                Key.System => keyEvent.SystemKey,
                Key.ImeProcessed => keyEvent.ImeProcessedKey,
                _ => keyEvent.Key,
            };
            var modifiers = Keyboard.Modifiers;

            if (key == Key.Escape && modifiers == ModifierKeys.None)
            {
                ShowStatus(null, false);
                Keyboard.ClearFocus();
                return;
            }
            if ((key == Key.Back || key == Key.Delete) && modifiers == ModifierKeys.None)
            {
                _settings.Hotkeys[action] = "";
                _store.Save(_settings);
                AddHistory(L("Горячая клавиша «{0}» отключена", label), "blue");
                ShowStatus(L("Отключена"), false);
                Keyboard.ClearFocus();
                return;
            }
            if (HotkeyGesture.IsModifierKey(key))
            {
                var held = HotkeyGesture.ModifiersText(modifiers);
                box.Text = held.Length > 0 ? held + "+…" : L("Нажмите сочетание…");
                return;
            }

            var gesture = new HotkeyGesture(modifiers, key);
            if (!gesture.IsUsable)
            {
                ShowStatus(L("Нужен Ctrl, Alt или Win вместе с обычной клавишей"), true);
                return;
            }
            var text = gesture.ToString();
            box.Text = text;
            var duplicate = HotkeyActionKeys.FirstOrDefault(other => other != action
                && string.Equals(HotkeyText(other), text, StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null)
            {
                ShowStatus(L("{0} уже назначена на «{1}»", text, HotkeyLabel(duplicate)), true);
                return;
            }
            if (_hotkeys?.Test(gesture) is { } conflict)
            {
                ShowStatus(Loc.Msg(conflict), true);
                return;
            }

            _settings.Hotkeys[action] = text;
            _store.Save(_settings);
            AddHistory(L("Горячая клавиша «{0}»: {1}", label, text), "blue");
            ShowStatus(L("Сохранено"), false);
            Keyboard.ClearFocus();
        };
        return panel;
    }

    private string HotkeyDisplay(string action)
    {
        var text = HotkeyText(action);
        return text.Length > 0 ? text : L("Не задано");
    }

    private void BuildOsdCard(StackPanel body)
    {
        var card = CardPanel(body, L("OSD-УВЕДОМЛЕНИЯ"));
        var osd = MakeCheckBox(L("Показывать OSD при смене режима горячей клавишей и в игровом профиле"), _settings.OsdEnabled);
        osd.Checked += (_, _) => { _settings.OsdEnabled = true; _store.Save(_settings); ShowOsd(L("OSD включён"), L("Так будет выглядеть уведомление"), OsdBlue); };
        osd.Unchecked += (_, _) => { _settings.OsdEnabled = false; _store.Save(_settings); };
        card.Children.Add(osd);

        card.Children.Add(ChoiceRow(L("Угол экрана"), OsdCorners(), _settings.OsdCorner, value =>
        {
            _settings.OsdCorner = value;
            _store.Save(_settings);
            ShowOsd(L("Положение OSD"), OsdCorners().First(corner => corner.Key == value).Name, OsdBlue);
        }));

        var durations = new[] { 1.0, 1.5, 2.0, 2.5, 3.0 }
            .Select(seconds => (seconds.ToString("0.0", CultureInfo.InvariantCulture),
                L("{0} с", seconds.ToString("0.0", CultureInfo.CurrentCulture))))
            .ToArray();
        var current = _settings.OsdDuration.ToString("0.0", CultureInfo.InvariantCulture);
        card.Children.Add(ChoiceRow(L("Длительность показа"), durations, current, value =>
        {
            _settings.OsdDuration = double.Parse(value, CultureInfo.InvariantCulture);
            _store.Save(_settings);
        }));

        var preview = new Button
        {
            Content = L("Показать пример"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
        };
        preview.Click += (_, _) =>
        {
            if (!_settings.OsdEnabled)
            {
                SetFooterWarning(L("OSD выключен — включите его, чтобы увидеть пример"));
                return;
            }
            ShowOsd(L("CPU Boost: {0}", PresetName("max")), L("От сети: {0} · От батареи: {1}", ModeDescription(2), ModeDescription(2)), OsdGreen);
        };
        card.Children.Add(preview);
    }

    // ---------- Экспорт и импорт настроек ----------

    private void BuildBackupCard(StackPanel body)
    {
        var card = CardPanel(body, L("РЕЗЕРВНАЯ КОПИЯ НАСТРОЕК"));
        card.Children.Add(Paragraph(
            L("В файл попадают профили, автоматизация, горячие клавиши, список игр, язык и оформление. Исходные значения схем питания, журнал и автозапуск привязаны к этому компьютеру и не переносятся."),
            12, false, "MutedBrush", new Thickness(0, 0, 0, 10)));
        var buttons = new WrapPanel();
        var export = new Button { Content = L("Экспортировать…"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 6) };
        export.Click += (_, _) => ExportSettings();
        var import = new Button { Content = L("Импортировать…"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 0, 6) };
        import.Click += (_, _) => ImportSettings();
        buttons.Children.Add(export);
        buttons.Children.Add(import);
        card.Children.Add(buttons);
    }

    private void ExportSettings()
    {
        var dialog = new SaveFileDialog
        {
            Title = L("Экспорт настроек CPU Boost Switch"),
            Filter = L("Настройки CPU Boost Switch (*.json)|*.json"),
            FileName = $"CPUBoostSwitch-settings-{DateTime.Now:yyyyMMdd}.json",
            DefaultExt = ".json",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _store.Export(_settings, dialog.FileName);
            AddHistory(L("Настройки экспортированы: {0}", Path.GetFileName(dialog.FileName)), "green");
            SetFooter(L("Настройки экспортированы"));
        }
        catch (Exception error)
        {
            MessageBox.Show(this, Loc.Msg(error.Message), L("Не удалось экспортировать настройки"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportSettings()
    {
        if (_applyBusy || _gameRestoreBusy)
        {
            SetFooterWarning(L("Подождите, применяются настройки…"));
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = L("Импорт настроек CPU Boost Switch"),
            Filter = L("Настройки CPU Boost Switch (*.json)|*.json|Все файлы (*.*)|*.*"),
        };
        if (dialog.ShowDialog(this) != true) return;
        if (MessageBox.Show(this,
                L("Текущие настройки будут заменены настройками из файла. Исходные значения схем питания, журнал и автозапуск останутся как есть.\n\nПродолжить?"),
                L("Импорт настроек"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            var imported = _store.ReadImport(dialog.FileName);
            // Данные, привязанные к этому компьютеру, не перезаписываем.
            imported.Backup = _settings.Backup;
            imported.ThermalOverrides = _settings.ThermalOverrides;
            imported.GameOverride = _settings.GameOverride;
            imported.History = _settings.History;
            imported.LastUpdateCheck = _settings.LastUpdateCheck;
            imported.ApplyStartup = _settings.ApplyStartup;
            imported.Normalize();

            if (_applyBusy || _gameRestoreBusy) throw new InvalidOperationException(L("Подождите, применяются настройки…"));
            if (!_store.Save(imported)) throw new IOException(_store.LastSaveError);
            _settings = imported;
            TelemetryService.PreferPreciseSensors = _settings.SensorSource == "precise";
            _lastAutoKey = null;
            _cachedGame = null;
            ApplyTheme();
            RegisterHotkeys();
            RefreshEvents();
            ApplyLanguage();
            AddHistory(L("Настройки импортированы из {0}", Path.GetFileName(dialog.FileName)), "green");
            SetFooter(L("Настройки импортированы"));
        }
        catch (Exception error)
        {
            MessageBox.Show(this, Loc.Msg(error.Message), L("Не удалось импортировать настройки"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------- Диагностика ----------

    private void BuildDiagnosticsCard(StackPanel body)
    {
        var card = CardPanel(body, L("ДИАГНОСТИКА"));
        card.Children.Add(Paragraph(
            L("Краткая сводка на английском для баг-репорта на GitHub: версии, процессор, датчики, права и состояние схемы питания. Пути к играм и журнал не включаются."),
            12, false, "MutedBrush", new Thickness(0, 0, 0, 10)));
        var status = Paragraph("", 12, false, "GoodBrush", new Thickness(0, 8, 0, 0));
        var copy = new Button { Content = L("Скопировать диагностику"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            var copied = CopyToClipboard(BuildDiagnostics());
            status.Text = copied ? L("Скопировано в буфер обмена") : L("Буфер обмена занят другой программой — попробуйте ещё раз");
            status.SetResourceReference(TextBlock.ForegroundProperty, copied ? "GoodBrush" : "BadBrush");
        };
        card.Children.Add(copy);
        card.Children.Add(status);
    }

    private static bool CopyToClipboard(string text)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(50);
            }
        }
        return false;
    }

    /// <summary>Сводка для баг-репорта. Всегда на английском — независимо от языка интерфейса.</summary>
    private string BuildDiagnostics()
    {
        static string OnOff(bool value) => value ? "on" : "off";
        static string Cooling(int? value) => value switch { 1 => "active", 0 => "passive", _ => "-" };
        static string Action(string action) => action switch
        {
            "eco" => "Economy", "balance" => "Balanced", "max" => "Maximum", "cycle" => "Cycle profiles", _ => "Boost toggle",
        };

        var builder = new StringBuilder();
        builder.AppendLine("CPU Boost Switch - diagnostics");
        var kind = UpdateService.CopyKind() switch { true => "installed", false => "portable", null => "unknown" };
        builder.AppendLine($"Version: {AppVersion} ({kind})");
        builder.AppendLine($"Windows: {WindowsVersion()}");
        builder.AppendLine($".NET: {Environment.Version}, {RuntimeInformation.ProcessArchitecture}");
        builder.AppendLine($"CPU: {CpuName()} ({Environment.ProcessorCount} logical)");
        builder.AppendLine($"Administrator: {(IsAdministrator() ? "yes" : "no")}");
        builder.AppendLine($"UI language: {Loc.Current} (setting: {_settings.Language})");
        builder.AppendLine($"Temperature sensor: {TelemetryService.LastTemperatureSource ?? "none"}; PawnIO: {(SensorService.IsPawnIoInstalled() ? "installed" : "not installed")}; setting: {_settings.SensorSource}");
        if (SensorService.LastError is { } sensorError) builder.AppendLine($"Sensor error: {sensorError}");
        if (_lastTelemetry is { } telemetry)
        {
            var temperature = telemetry.TemperatureC is double t ? t.ToString("0.#", CultureInfo.InvariantCulture) + " C" : "-";
            var frequency = telemetry.FrequencyMhz is double f ? f.ToString("0", CultureInfo.InvariantCulture) + " MHz" : "-";
            var power = telemetry.OnAc switch { true => "AC", false => "battery", _ => "unknown" };
            builder.AppendLine($"Now: temperature {temperature}, frequency {frequency}, power {power}");
        }
        builder.AppendLine($"Power plan: {_scheme?.Name ?? "-"} ({_scheme?.Guid ?? "-"})");
        builder.AppendLine(_modes is { } modes ? $"PERFBOOSTMODE: AC {modes.Ac}, DC {modes.Dc}" : "PERFBOOSTMODE: -");
        builder.AppendLine($"Profiles (AC/DC): Economy {_settings.BoostEcoAc}/{_settings.BoostEcoDc}, Balanced {_settings.BoostBalanceAc}/{_settings.BoostBalanceDc}, Maximum {_settings.BoostMaxAc}/{_settings.BoostMaxDc}");
        var extras = _extras ?? PowerExtras.None;
        builder.AppendLine($"PROCTHROTTLEMAX: AC {Percent(extras.ThrottleAc)}, DC {Percent(extras.ThrottleDc)}; SYSCOOLPOL: AC {Cooling(extras.CoolingAc)}, DC {Cooling(extras.CoolingDc)}");
        if (_powerStateError is { } powerError) builder.AppendLine($"Power plan error: {powerError}");

        if (!_settings.HotkeysEnabled)
        {
            builder.AppendLine("Hotkeys: off");
        }
        else
        {
            var hotkeys = HotkeyActionKeys.Select(action =>
            {
                var text = HotkeyText(action);
                var failed = _hotkeyErrors.TryGetValue(action, out var value) && value is not null;
                return $"{Action(action)} = {(text.Length > 0 ? text : "none")}{(failed ? " [registration failed]" : "")}";
            });
            builder.AppendLine("Hotkeys: " + string.Join("; ", hotkeys));
        }
        builder.AppendLine($"Automation: power source {OnOff(_settings.AutoPower)}, thermal {OnOff(_settings.ThermalEnabled)} ({_settings.ThermalLimit.ToString("0.#", CultureInfo.InvariantCulture)}/{_settings.ThermalRestore.ToString("0.#", CultureInfo.InvariantCulture)} C), game profile {OnOff(_settings.GameEnabled)} ({_settings.GamePaths.Count} games, {_settings.GameBoostModes.Count} with own mode), fullscreen {OnOff(_settings.FullscreenAuto)}, return delay {_settings.ReturnDelaySeconds} s");
        builder.AppendLine($"Startup: {OnOff(_settings.ApplyStartup)}; minimized: {OnOff(_settings.StartMinimized)}; OSD: {OnOff(_settings.OsdEnabled)} ({_settings.OsdCorner}, {_settings.OsdDuration.ToString("0.0", CultureInfo.InvariantCulture)} s)");
        return builder.ToString();
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string WindowsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName") as string ?? "Windows";
            var display = key?.GetValue("DisplayVersion") as string ?? key?.GetValue("ReleaseId") as string ?? "";
            var build = key?.GetValue("CurrentBuildNumber") as string ?? "";
            var revision = key?.GetValue("UBR") is int ubr ? "." + ubr : "";
            // В реестре Windows 11 по-прежнему называется «Windows 10» — отличаем по номеру сборки.
            if (int.TryParse(build, out var number) && number >= 22000) product = product.Replace("Windows 10", "Windows 11");
            return $"{product} {display} (build {build}{revision})".Replace("  ", " ");
        }
        catch
        {
            return Environment.OSVersion.VersionString;
        }
    }

    private static string CpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string)?.Trim() is { Length: > 0 } name ? name : "unknown";
        }
        catch
        {
            return "unknown";
        }
    }
}
