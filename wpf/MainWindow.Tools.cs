using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace CPUBoostSwitch;

/// <summary>Горячие клавиши и OSD, экспорт и импорт настроек, диагностика.</summary>
public partial class MainWindow
{
    private const int HotkeyBaseId = 0xB001;

    private static readonly (string Action, string Label)[] HotkeyActions =
    {
        ("eco", "Экономия"),
        ("balance", "Баланс"),
        ("max", "Максимум"),
        ("toggle", "Boost вкл/выкл"),
    };

    private static readonly (string Key, string Name)[] OsdCorners =
    {
        ("top-left", "Слева сверху"),
        ("top-right", "Справа сверху"),
        ("bottom-left", "Слева снизу"),
        ("bottom-right", "Справа снизу"),
    };

    /// <summary>Результат последней регистрации: действие → текст ошибки (null — успешно).</summary>
    private readonly Dictionary<string, string?> _hotkeyErrors = new();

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
        for (var index = 0; index < HotkeyActions.Length; index++)
        {
            var action = HotkeyActions[index].Action;
            if (!_settings.Hotkeys.TryGetValue(action, out var text) || string.IsNullOrWhiteSpace(text)) continue;
            string? error;
            if (HotkeyGesture.TryParse(text, out var gesture))
                error = _hotkeys.Register(HotkeyBaseId + index, gesture, () => RunHotkeyAction(action));
            else
                error = $"{text} не распознана";
            _hotkeyErrors[action] = error;
            if (error is not null) failures.Add(error);
        }

        // Конфликт одной комбинации не мешает работе остальных.
        if (!logFailures) return;
        foreach (var failure in failures) AddHistory("Горячая клавиша " + failure, "yellow");
        if (failures.Count > 0) SetFooterWarning("Часть горячих клавиш занята другими программами — подробности в журнале");
    }

    private void RunHotkeyAction(string action)
    {
        if (action == "toggle") _ = HotkeyToggleAsync();
        else _ = HotkeyPresetAsync(action);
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

    /// <summary>Boost выкл ↔ последний режим с Boost («Баланс» или «Максимум»).</summary>
    private async Task HotkeyToggleAsync()
    {
        if (_modes is null) await RefreshPowerStateAsync();
        var boostOff = _modes is { } modes && modes.Ac == 0 && modes.Dc == 0;
        await HotkeyPresetAsync(boostOff ? _settings.LastBoostPreset : "eco");
    }

    private string HotkeyText(string action) =>
        _settings.Hotkeys.TryGetValue(action, out var text) && !string.IsNullOrWhiteSpace(text) ? text : "";

    /// <summary>Подсказка для карточек профилей: « Горячая клавиша: Ctrl+Alt+1.» или пустая строка.</summary>
    private string HotkeyHint(string action)
    {
        var text = HotkeyText(action);
        return _settings.HotkeysEnabled && text.Length > 0 ? $" Горячая клавиша: {text}." : "";
    }

    private void BuildHotkeyCard(StackPanel body)
    {
        var card = CardPanel(body, "ГОРЯЧИЕ КЛАВИШИ");
        var enabled = MakeCheckBox("Глобальные горячие клавиши (работают и в играх)", _settings.HotkeysEnabled);
        enabled.Checked += (_, _) =>
        {
            _settings.HotkeysEnabled = true;
            _store.Save(_settings);
            AddHistory("Горячие клавиши включены", "blue");
            RegisterHotkeys();
            NavigateTo("settings");
        };
        enabled.Unchecked += (_, _) =>
        {
            _settings.HotkeysEnabled = false;
            _store.Save(_settings);
            _hotkeys?.UnregisterAll();
            _hotkeyErrors.Clear();
            AddHistory("Горячие клавиши выключены", "blue");
        };
        card.Children.Add(enabled);
        card.Children.Add(Paragraph(
            "Нажмите на поле и затем нужное сочетание с Ctrl, Alt или Win. Backspace — отключить клавишу, Esc — отмена. Boost вкл/выкл возвращает последний режим с Boost.",
            12, false, "MutedBrush", new Thickness(0, 6, 0, 0)));
        foreach (var (action, label) in HotkeyActions) card.Children.Add(HotkeyRow(action, label));

        var reset = new Button
        {
            Content = "Сбросить по умолчанию",
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            _settings.Hotkeys = new Dictionary<string, string>(AppSettings.DefaultHotkeys);
            _store.Save(_settings);
            AddHistory("Горячие клавиши сброшены по умолчанию", "blue");
            RegisterHotkeys();
            NavigateTo("settings");
        };
        card.Children.Add(reset);
    }

    private UIElement HotkeyRow(string action, string label)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var row = new DockPanel { LastChildFill = false };
        var box = new TextBox
        {
            Width = 190,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Padding = new Thickness(8),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
            Text = HotkeyDisplay(action),
            ToolTip = "Нажмите и введите сочетание. Backspace — отключить, Esc — отмена.",
        };
        DockPanel.SetDock(box, Dock.Right);
        row.Children.Add(box);
        var caption = Paragraph(label, 14, false, "MutedBrush");
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        panel.Children.Add(row);

        var status = Paragraph("", 12, false, "BadBrush", new Thickness(0, 4, 0, 0));
        status.HorizontalAlignment = HorizontalAlignment.Right;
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
            box.Text = "Нажмите сочетание…";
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
                AddHistory($"Горячая клавиша «{label}» отключена", "blue");
                ShowStatus("Отключена", false);
                Keyboard.ClearFocus();
                return;
            }
            if (HotkeyGesture.IsModifierKey(key))
            {
                var held = HotkeyGesture.ModifiersText(modifiers);
                box.Text = held.Length > 0 ? held + "+…" : "Нажмите сочетание…";
                return;
            }

            var gesture = new HotkeyGesture(modifiers, key);
            if (!gesture.IsUsable)
            {
                ShowStatus("Нужен Ctrl, Alt или Win вместе с обычной клавишей", true);
                return;
            }
            var text = gesture.ToString();
            box.Text = text;
            var duplicate = HotkeyActions.FirstOrDefault(other => other.Action != action
                && string.Equals(HotkeyText(other.Action), text, StringComparison.OrdinalIgnoreCase));
            if (duplicate.Action is not null)
            {
                ShowStatus($"{text} уже назначена на «{duplicate.Label}»", true);
                return;
            }
            if (_hotkeys?.Test(gesture) is { } conflict)
            {
                ShowStatus(conflict, true);
                return;
            }

            _settings.Hotkeys[action] = text;
            _store.Save(_settings);
            AddHistory($"Горячая клавиша «{label}»: {text}", "blue");
            ShowStatus("Сохранено", false);
            Keyboard.ClearFocus();
        };
        return panel;
    }

    private string HotkeyDisplay(string action)
    {
        var text = HotkeyText(action);
        return text.Length > 0 ? text : "Не задано";
    }

    private void BuildOsdCard(StackPanel body)
    {
        var card = CardPanel(body, "OSD-УВЕДОМЛЕНИЯ");
        var osd = MakeCheckBox("Показывать OSD при смене режима горячей клавишей и в игровом профиле", _settings.OsdEnabled);
        osd.Checked += (_, _) => { _settings.OsdEnabled = true; _store.Save(_settings); ShowOsd("OSD включён", "Так будет выглядеть уведомление", OsdBlue); };
        osd.Unchecked += (_, _) => { _settings.OsdEnabled = false; _store.Save(_settings); };
        card.Children.Add(osd);

        card.Children.Add(ChoiceRow("Угол экрана", OsdCorners, _settings.OsdCorner, value =>
        {
            _settings.OsdCorner = value;
            _store.Save(_settings);
            ShowOsd("Положение OSD", OsdCorners.First(corner => corner.Key == value).Name, OsdBlue);
        }));

        var durations = new[] { 1.0, 1.5, 2.0, 2.5, 3.0 }
            .Select(seconds => (seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                seconds.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " с"))
            .ToArray();
        var current = _settings.OsdDuration.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        card.Children.Add(ChoiceRow("Длительность показа", durations, current, value =>
        {
            _settings.OsdDuration = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            _store.Save(_settings);
        }));

        var preview = new Button
        {
            Content = "Показать пример",
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
        };
        preview.Click += (_, _) =>
        {
            if (!_settings.OsdEnabled)
            {
                SetFooterWarning("OSD выключен — включите его, чтобы увидеть пример");
                return;
            }
            ShowOsd("CPU Boost: Максимум", "От сети: Агрессивный · От батареи: Агрессивный", OsdGreen);
        };
        card.Children.Add(preview);
    }

    private UIElement ChoiceRow(string label, (string Key, string Name)[] options, string selected, Action<string> change)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var combo = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Right };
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

    // ---------- Экспорт и импорт настроек ----------

    private void BuildBackupCard(StackPanel body)
    {
        var card = CardPanel(body, "РЕЗЕРВНАЯ КОПИЯ НАСТРОЕК");
        card.Children.Add(Paragraph(
            "В файл попадают профили, автоматизация, горячие клавиши, список игр и оформление. Исходные значения схем питания, журнал и автозапуск привязаны к этому компьютеру и не переносятся.",
            12, false, "MutedBrush", new Thickness(0, 0, 0, 10)));
        var buttons = new WrapPanel();
        var export = new Button { Content = "Экспортировать…", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        export.Click += (_, _) => ExportSettings();
        var import = new Button { Content = "Импортировать…", Style = (Style)FindResource("FlatButton") };
        import.Click += (_, _) => ImportSettings();
        buttons.Children.Add(export);
        buttons.Children.Add(import);
        card.Children.Add(buttons);
    }

    private void ExportSettings()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт настроек CPU Boost Switch",
            Filter = "Настройки CPU Boost Switch (*.json)|*.json",
            FileName = $"CPUBoostSwitch-settings-{DateTime.Now:yyyyMMdd}.json",
            DefaultExt = ".json",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _store.Export(_settings, dialog.FileName);
            AddHistory("Настройки экспортированы: " + Path.GetFileName(dialog.FileName), "green");
            SetFooter("Настройки экспортированы");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Не удалось экспортировать настройки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportSettings()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт настроек CPU Boost Switch",
            Filter = "Настройки CPU Boost Switch (*.json)|*.json|Все файлы (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        if (MessageBox.Show(this,
                "Текущие настройки будут заменены настройками из файла. Исходные значения схем питания, журнал и автозапуск останутся как есть.\n\nПродолжить?",
                "Импорт настроек", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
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

            _settings = imported;
            _store.Save(_settings);
            TelemetryService.PreferPreciseSensors = _settings.SensorSource == "precise";
            _lastAutoKey = null;
            _cachedGame = null;
            ApplyTheme();
            RegisterHotkeys();
            RefreshEvents();
            UpdateTray();
            AddHistory("Настройки импортированы из " + Path.GetFileName(dialog.FileName), "green");
            SetFooter("Настройки импортированы");
            NavigateTo("settings");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Не удалось импортировать настройки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------- Диагностика ----------

    private void BuildDiagnosticsCard(StackPanel body)
    {
        var card = CardPanel(body, "ДИАГНОСТИКА");
        card.Children.Add(Paragraph(
            "Краткая сводка для баг-репорта на GitHub: версии, процессор, датчики, права и состояние схемы питания. Пути к играм и журнал не включаются.",
            12, false, "MutedBrush", new Thickness(0, 0, 0, 10)));
        var status = Paragraph("", 12, false, "GoodBrush", new Thickness(0, 8, 0, 0));
        var copy = new Button { Content = "Скопировать диагностику", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            var copied = CopyToClipboard(BuildDiagnostics());
            status.Text = copied ? "Скопировано в буфер обмена" : "Буфер обмена занят другой программой — попробуйте ещё раз";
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

    private string BuildDiagnostics()
    {
        var builder = new StringBuilder();
        builder.AppendLine("CPU Boost Switch — диагностика");
        builder.AppendLine($"Версия: {AppVersion} ({(UpdateService.IsInstalledCopy() ? "установленная" : "портативная")})");
        builder.AppendLine($"Windows: {WindowsVersion()}");
        builder.AppendLine($".NET: {Environment.Version}, {RuntimeInformation.ProcessArchitecture}");
        builder.AppendLine($"Процессор: {CpuName()} ({Environment.ProcessorCount} логических)");
        builder.AppendLine($"Права администратора: {(IsAdministrator() ? "да" : "нет")}");
        builder.AppendLine($"Датчик температуры: {SensorLabel(TelemetryService.LastTemperatureSource)}; PawnIO: {(SensorService.IsPawnIoInstalled() ? "установлен" : "не установлен")}; в настройках: {(_settings.SensorSource == "precise" ? "точные" : "ACPI")}");
        if (SensorService.LastError is { } sensorError) builder.AppendLine($"Ошибка датчиков: {sensorError}");
        if (_lastTelemetry is { } telemetry)
            builder.AppendLine($"Сейчас: температура {(telemetry.TemperatureC is double t ? $"{t:0.#} °C" : "—")}, частота {(telemetry.FrequencyMhz is double f ? $"{f:0} МГц" : "—")}, питание {(telemetry.OnAc switch { true => "сеть", false => "батарея", _ => "неизвестно" })}");
        builder.AppendLine($"Схема питания: {_scheme?.Name ?? "—"} ({_scheme?.Guid ?? "—"})");
        builder.AppendLine(_modes is { } modes ? $"PERFBOOSTMODE: сеть {modes.Ac}, батарея {modes.Dc}" : "PERFBOOSTMODE: —");
        var extras = _extras ?? PowerExtras.None;
        builder.AppendLine($"PROCTHROTTLEMAX: сеть {Percent(extras.ThrottleAc)}, батарея {Percent(extras.ThrottleDc)}; SYSCOOLPOL: сеть {CoolingValueName(extras.CoolingAc)}, батарея {CoolingValueName(extras.CoolingDc)}");
        if (_powerStateError is { } powerError) builder.AppendLine($"Ошибка схемы питания: {powerError}");

        if (!_settings.HotkeysEnabled)
        {
            builder.AppendLine("Горячие клавиши: выключены");
        }
        else
        {
            var hotkeys = HotkeyActions.Select(item =>
            {
                var text = HotkeyText(item.Action);
                var error = _hotkeyErrors.TryGetValue(item.Action, out var value) ? value : null;
                return $"{item.Label} = {(text.Length > 0 ? text : "не задано")}{(error is null ? "" : " [" + error + "]")}";
            });
            builder.AppendLine("Горячие клавиши: " + string.Join("; ", hotkeys));
        }
        builder.AppendLine($"Автоматизация: по питанию {OnOff(_settings.AutoPower)}, термозащита {OnOff(_settings.ThermalEnabled)} ({FormatLimit(_settings.ThermalLimit)}/{FormatLimit(_settings.ThermalRestore)} °C), игровой профиль {OnOff(_settings.GameEnabled)} (игр: {_settings.GamePaths.Count}), полноэкранный режим {OnOff(_settings.FullscreenAuto)}, задержка {_settings.ReturnDelaySeconds} с");
        builder.AppendLine($"Автозапуск: {OnOff(_settings.ApplyStartup)}; свёрнутым: {OnOff(_settings.StartMinimized)}; OSD: {OnOff(_settings.OsdEnabled)} ({_settings.OsdCorner}, {_settings.OsdDuration:0.0} с)");
        return builder.ToString();
    }

    private static string OnOff(bool value) => value ? "вкл" : "выкл";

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
            return $"{product} {display} (сборка {build}{revision})".Replace("  ", " ");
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
            return (key?.GetValue("ProcessorNameString") as string)?.Trim() is { Length: > 0 } name ? name : "неизвестен";
        }
        catch
        {
            return "неизвестен";
        }
    }
}
