using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace CPUBoostSwitch;

/// <summary>
/// Игровой профиль (список игр, сканер, полноэкранный режим, задержка возврата),
/// гистерезис термозащиты и расширенное управление питанием (PROCTHROTTLEMAX, SYSCOOLPOL).
/// </summary>
public partial class MainWindow
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private StackPanel? _gameListPanel;
    private string? _boostSource;
    private DateTime? _sourceGoneSince;
    private int _gameCheckCounter;
    private string? _cachedGame;
    private string? _lastExtrasWarning;

    // ---------- Источники игрового режима ----------

    /// <summary>Игры из списка и (опционально) любые полноэкранные приложения включают «Максимум».</summary>
    private async Task CheckBoostSourcesAsync()
    {
        string? source = null;
        if (_settings.GameEnabled && _settings.GamePaths.Count > 0)
        {
            // Список процессов снимаем раз в секунду (каждый второй тик), а не каждые 0,5 с.
            if (_gameCheckCounter++ % 2 == 0)
            {
                var paths = _settings.GamePaths.ToList();
                _cachedGame = await Task.Run(() => FindRunningGame(paths));
            }
            if (_cachedGame is { } game) source = Path.GetFileName(game);
        }
        else
        {
            _cachedGame = null;
        }

        if (source is null && _settings.FullscreenAuto)
        {
            var app = FullscreenWatcher.DetectFullscreenApp(_settings.FullscreenExclusions);
            if (app is not null) source = app + " (полноэкранный режим)";
        }

        if (source is not null)
        {
            _sourceGoneSince = null;
            if (!_gameWasRunning)
            {
                _gameWasRunning = true;
                _boostSource = source;
                _nextGameApplyAttempt = DateTime.MinValue;
                if (_settings.GameOverride is null && _scheme is not null && _modes is { } current)
                {
                    var snapshot = new GameSnapshot
                    {
                        Scheme = _scheme.Guid, Name = _scheme.Name, Ac = current.Ac, Dc = current.Dc, Game = source,
                        SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                    };
                    snapshot.SetExtras(_extras);
                    _settings.GameOverride = snapshot;
                    _store.Save(_settings);
                }
                AddHistory("Игровой профиль: " + source, "blue");
                if (!_settings.OsdEnabled) Notify("Игровой профиль", $"{source}. Применяю «Максимум».");
            }
            if (_modes is { } modes && modes != (2, 2) && !_thermalActive && !_applyBusy
                && DateTime.UtcNow >= _nextGameApplyAttempt)
            {
                // Игровой режим временный: preset = null, чтобы не перезаписать профиль автозапуска.
                if (await ApplyModesAsync(2, 2, $"Игровой профиль ({source}): режим «Максимум»", quiet: true, extras: PresetExtras("max")))
                    ShowOsd("Игровой профиль", $"{source} — режим «Максимум»", OsdGreen);
                else
                    _nextGameApplyAttempt = DateTime.UtcNow + RetryDelay; // без спама каждые 0,5 с
            }
        }
        else if (_gameWasRunning || _settings.GameOverride is not null)
        {
            // Задержка возврата: короткий Alt+Tab или перезапуск игры не дёргает режим.
            _sourceGoneSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _sourceGoneSince.Value >= TimeSpan.FromSeconds(_settings.ReturnDelaySeconds))
            {
                _sourceGoneSince = null;
                await FinishGameProfileAsync();
            }
        }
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
    /// Первая запущенная игра из списка. Один снимок процессов на все игры; полный путь читается только
    /// для процессов с подходящим именем. Если путь узнать нельзя, процесс НЕ считается игрой.
    /// </summary>
    private static string? FindRunningGame(IReadOnlyList<string> gamePaths)
    {
        var byName = new Dictionary<string, List<(string Original, string Full)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in gamePaths)
        {
            try
            {
                var full = Path.GetFullPath(path);
                var name = Path.GetFileNameWithoutExtension(full);
                if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<(string, string)>();
                list.Add((path, full));
            }
            catch { }
        }
        if (byName.Count == 0) return null;

        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (!byName.TryGetValue(process.ProcessName, out var candidates)) continue;
                    var processPath = GetProcessPath(process.Id);
                    if (processPath is null) continue;
                    var full = Path.GetFullPath(processPath);
                    foreach (var candidate in candidates)
                        if (string.Equals(candidate.Full, full, StringComparison.OrdinalIgnoreCase)) return candidate.Original;
                }
                catch { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return null;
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
                    var desiredExtras = snapshot.Extras;
                    if (_settings.AutoPower && _lastPowerSource is { } onAc)
                    {
                        var key = onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile;
                        desiredAc = Presets[key].Ac;
                        desiredDc = Presets[key].Dc;
                        desiredExtras = PresetExtras(key);
                    }
                    var schemeGuid = snapshot.Scheme;
                    var warning = await Task.Run(() =>
                    {
                        // Если пользователь сам поменял режим во время игры — не трогаем.
                        if (PowerControl.ReadModes(schemeGuid) != (2, 2)) return null;
                        PowerControl.ApplyModes(schemeGuid, desiredAc, desiredDc);
                        return PowerControl.WriteExtras(schemeGuid, desiredExtras);
                    });
                    ReportExtrasWarning(warning);
                    var source = string.IsNullOrEmpty(snapshot.Game) ? _boostSource ?? "игра" : snapshot.Game;
                    AddHistory($"Игровой профиль завершён ({source}): восстановлен предыдущий режим", "green");
                    if (_settings.OsdEnabled) ShowOsd("Игровой профиль завершён", "Предыдущий режим CPU Boost восстановлен", OsdBlue);
                    else Notify("Игровой профиль завершён", "Предыдущий режим CPU Boost восстановлен.");
                }
                catch (Exception error) { SetFooter("Не удалось восстановить режим после игры: " + error.Message, true); }
            }
            _settings.GameOverride = null;
            _gameWasRunning = false;
            _boostSource = null;
            _sourceGoneSince = null;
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
        if (_settings.GameEnabled && _settings.GamePaths.Count > 0)
        {
            var paths = _settings.GamePaths.ToList();
            if (await Task.Run(() => FindRunningGame(paths)) is not null)
            {
                _gameWasRunning = true;
                return;
            }
        }
        try
        {
            var warning = await Task.Run(() =>
            {
                if (PowerControl.ReadModes(snapshot.Scheme) != (2, 2)) return null;
                PowerControl.ApplyModes(snapshot.Scheme, snapshot.Ac, snapshot.Dc);
                return PowerControl.WriteExtras(snapshot.Scheme, snapshot.Extras);
            });
            ReportExtrasWarning(warning);
            _settings.GameOverride = null;
            _store.Save(_settings);
            AddHistory("Восстановлен профиль после незавершённого игрового режима", "yellow");
        }
        catch (Exception error) { SetFooter("Восстановление игрового профиля: " + error.Message, true); }
    }

    // ---------- Расширенное управление питанием ----------

    /// <summary>
    /// PROCTHROTTLEMAX и SYSCOOLPOL для профиля. Ограничение частоты трогаем, только если оно включено
    /// (меньше 100% хотя бы для одного источника питания): иначе не перезаписываем собственную
    /// настройку пользователя (например, трюк «99% вместо отключения Boost»).
    /// </summary>
    private PowerExtras PresetExtras(string preset)
    {
        int? throttleAc = null, throttleDc = null;
        if (_settings.EcoMaxStateAc < 100 || _settings.EcoMaxStateDc < 100)
        {
            throttleAc = preset == "eco" ? _settings.EcoMaxStateAc : 100;
            throttleDc = preset == "eco" ? _settings.EcoMaxStateDc : 100;
        }
        var cooling = preset switch
        {
            "eco" => _settings.CoolingEco,
            "balance" => _settings.CoolingBalance,
            _ => _settings.CoolingMax,
        };
        int? policy = cooling == "active" ? 1 : cooling == "passive" ? 0 : null;
        return new PowerExtras(throttleAc, throttleDc, policy, policy);
    }

    private void ReportExtrasWarning(string? warning)
    {
        // Одно и то же предупреждение (например, «политика охлаждения не поддерживается») пишем в журнал один раз.
        if (warning is null || warning == _lastExtrasWarning) return;
        _lastExtrasWarning = warning;
        AddHistory(warning, "yellow");
    }

    private string? CurrentPresetKey()
    {
        if (_modes is not { } modes) return null;
        if (modes == (0, 0)) return "eco";
        if (modes == (2, 0)) return "balance";
        if (modes == (2, 2)) return "max";
        return null;
    }

    private async Task ApplyExtrasNowAsync(PowerExtras extras)
    {
        if (extras.IsEmpty || _scheme is null) return;
        var scheme = _scheme.Guid;
        try
        {
            var (warning, current) = await Task.Run(() => (PowerControl.WriteExtras(scheme, extras), PowerControl.ReadExtras(scheme)));
            _extras = current;
            ReportExtrasWarning(warning);
            UpdatePowerStateUi();
        }
        catch (Exception error)
        {
            SetFooter("Дополнительные параметры питания: " + error.Message, true);
        }
    }

    private void UpdatePowerMonitorValues()
    {
        if (_modes is { } modes)
            SetMonitorValue("Режим Boost", $"Сеть: {ModeDescription(modes.Ac)} ({modes.Ac}) · Батарея: {ModeDescription(modes.Dc)} ({modes.Dc})");
        var extras = _extras ?? PowerExtras.None;
        SetMonitorValue("Макс. состояние процессора", extras.ThrottleAc is null && extras.ThrottleDc is null
            ? "Нет данных"
            : $"Сеть: {Percent(extras.ThrottleAc)} · Батарея: {Percent(extras.ThrottleDc)}");
        SetMonitorValue("Политика охлаждения", extras.CoolingAc is null && extras.CoolingDc is null
            ? "Недоступна на этом устройстве"
            : $"Сеть: {CoolingValueName(extras.CoolingAc)} · Батарея: {CoolingValueName(extras.CoolingDc)}");
    }

    private static string Percent(int? value) => value is { } number ? $"{number}%" : "—";

    private static string CoolingValueName(int? value) => value switch
    {
        1 => "активная",
        0 => "пассивная",
        _ => "—",
    };

    private static string CoolingName(string value) => value switch
    {
        "active" => "активная",
        "passive" => "пассивная",
        _ => "не менять",
    };

    // ---------- Настройки: термозащита ----------

    private void BuildThermalCard(StackPanel body)
    {
        var card = CardPanel(body, "ТЕМПЕРАТУРНАЯ ЗАЩИТА");
        var thermal = MakeCheckBox("Временно выключать Boost при высокой температуре", _settings.ThermalEnabled);
        thermal.Checked += (_, _) => { _settings.ThermalEnabled = true; _thermalSensorWarned = false; _store.Save(_settings); AddHistory("Защита по температуре включена", "yellow"); };
        thermal.Unchecked += async (_, _) =>
        {
            _settings.ThermalEnabled = false;
            _store.Save(_settings);
            AddHistory("Защита по температуре выключена", "blue");
            if (_thermalActive) await RestoreThermalOverridesAsync();
        };
        card.Children.Add(thermal);

        TextBox? limitBox = null;
        TextBox? restoreBox = null;
        void Commit(TextBox _)
        {
            if (limitBox is not null && restoreBox is not null) SaveThermalLimits(limitBox, restoreBox);
        }
        limitBox = NumberRow(card, "Выключать Boost при, °C (60–105)", FormatLimit(_settings.ThermalLimit), Commit);
        restoreBox = NumberRow(card, "Возвращать Boost после остывания до, °C", FormatLimit(_settings.ThermalRestore), Commit);
        card.Children.Add(Paragraph(
            "Два порога защищают от «качелей»: Boost выключается на первом и возвращается только после остывания до второго.",
            12, false, "MutedBrush", new Thickness(0, 10, 0, 0)));
    }

    private void SaveThermalLimits(TextBox limitBox, TextBox restoreBox)
    {
        var oldLimit = _settings.ThermalLimit;
        var oldRestore = _settings.ThermalRestore;
        var limit = oldLimit;
        var restore = oldRestore;

        if (TryParseNumber(limitBox.Text, out var newLimit) && newLimit >= 60 && newLimit <= 105)
            limit = Math.Round(newLimit, 1);
        else
            SetFooterWarning("Порог выключения: введите число от 60 до 105");

        if (TryParseNumber(restoreBox.Text, out var newRestore) && newRestore >= 50 && newRestore < limit)
        {
            restore = Math.Round(newRestore, 1);
        }
        else
        {
            if (restore >= limit) restore = Math.Max(50, limit - 10);
            SetFooterWarning($"Порог возврата должен быть от 50 °C и ниже порога выключения ({FormatLimit(limit)} °C)");
        }

        limitBox.Text = FormatLimit(limit);
        restoreBox.Text = FormatLimit(restore);
        if (Math.Abs(limit - oldLimit) < 0.05 && Math.Abs(restore - oldRestore) < 0.05) return;
        _settings.ThermalLimit = limit;
        _settings.ThermalRestore = restore;
        _store.Save(_settings);
        AddHistory($"Температурная защита: выключение при {FormatLimit(limit)} °C, возврат при {FormatLimit(restore)} °C", "blue");
    }

    // ---------- Настройки: игровой профиль ----------

    private void BuildGameCard(StackPanel body)
    {
        var card = CardPanel(body, "ИГРОВОЙ ПРОФИЛЬ");
        var game = MakeCheckBox("Включать «Максимум», пока запущена игра из списка", _settings.GameEnabled);
        game.Checked += (_, _) => { _settings.GameEnabled = true; _store.Save(_settings); AddHistory("Игровой профиль включён", "blue"); };
        game.Unchecked += async (_, _) =>
        {
            _settings.GameEnabled = false;
            _cachedGame = null;
            _store.Save(_settings);
            AddHistory("Игровой профиль выключен", "blue");
            if (_gameWasRunning || _settings.GameOverride is not null) await FinishGameProfileAsync();
        };
        card.Children.Add(game);

        _gameListPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        card.Children.Add(_gameListPanel);
        RenderGameList();

        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var browse = new Button { Content = "Добавить .exe", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        browse.Click += (_, _) => BrowseGames();
        var scan = new Button { Content = "Найти игры (Steam, Epic, GOG)", Style = (Style)FindResource("FlatButton") };
        scan.Click += async (_, _) => await ScanGamesAsync(scan);
        actions.Children.Add(browse);
        actions.Children.Add(scan);
        card.Children.Add(actions);

        var fullscreen = MakeCheckBox("Включать «Максимум» для любого полноэкранного приложения", _settings.FullscreenAuto);
        fullscreen.Margin = new Thickness(0, 16, 0, 0);
        fullscreen.Checked += (_, _) => { _settings.FullscreenAuto = true; _store.Save(_settings); AddHistory("Авто-режим для полноэкранных приложений включён", "blue"); };
        fullscreen.Unchecked += (_, _) => { _settings.FullscreenAuto = false; _store.Save(_settings); AddHistory("Авто-режим для полноэкранных приложений выключен", "blue"); };
        card.Children.Add(fullscreen);
        card.Children.Add(Paragraph(
            "Исключения — имена процессов через запятую. Браузеры и плееры уже в списке, чтобы видео на весь экран не включало «Максимум».",
            12, false, "MutedBrush", new Thickness(0, 8, 0, 6)));
        var exclusions = new TextBox
        {
            Text = string.Join(", ", _settings.FullscreenExclusions),
            Padding = new Thickness(8),
            TextWrapping = TextWrapping.Wrap,
        };
        exclusions.LostFocus += (_, _) => SaveExclusions(exclusions);
        card.Children.Add(exclusions);
        var reset = new Button
        {
            Content = "Сбросить исключения",
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            _settings.FullscreenExclusions = new List<string>(AppSettings.DefaultFullscreenExclusions);
            _store.Save(_settings);
            exclusions.Text = string.Join(", ", _settings.FullscreenExclusions);
            AddHistory("Исключения полноэкранного режима сброшены", "blue");
        };
        card.Children.Add(reset);

        NumberRow(card, "Задержка возврата после закрытия игры или Alt+Tab, с (0–30)",
            _settings.ReturnDelaySeconds.ToString(CultureInfo.InvariantCulture), SaveReturnDelay);
    }

    private void RenderGameList()
    {
        if (_gameListPanel is null) return;
        _gameListPanel.Children.Clear();
        if (_settings.GamePaths.Count == 0)
        {
            _gameListPanel.Children.Add(Paragraph("Список игр пуст. Добавьте .exe вручную или найдите установленные игры.", 13, false, "MutedBrush"));
            return;
        }
        foreach (var path in _settings.GamePaths.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var remove = new Button
            {
                Content = "Удалить",
                Style = (Style)FindResource("FlatButton"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            remove.Click += (_, _) => RemoveGame(path);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var info = new StackPanel();
            info.Children.Add(Paragraph(Path.GetFileNameWithoutExtension(path), 14, true, "TextBrush"));
            var location = Paragraph(path, 11, false, "MutedBrush");
            location.TextWrapping = TextWrapping.NoWrap;
            location.TextTrimming = TextTrimming.CharacterEllipsis;
            location.ToolTip = path;
            info.Children.Add(location);
            row.Children.Add(info);
            _gameListPanel.Children.Add(row);
        }
    }

    private void AddGames(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var raw in paths)
        {
            var path = raw.Trim().Trim('"');
            if (path.Length == 0 || _settings.GamePaths.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            _settings.GamePaths.Add(path);
            added++;
        }
        if (added == 0) return;
        _settings.GameEnabled = true;
        _cachedGame = null;
        _store.Save(_settings);
        AddHistory($"Добавлено игр в игровой профиль: {added}", "blue");
        NavigateTo("settings");
    }

    private void RemoveGame(string path)
    {
        if (!_settings.GamePaths.Remove(path)) return;
        _cachedGame = null;
        _store.Save(_settings);
        AddHistory("Удалена игра из профиля: " + Path.GetFileName(path), "blue");
        RenderGameList();
    }

    private void BrowseGames()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите исполняемые файлы игр",
            Filter = "Приложения Windows (*.exe)|*.exe|Все файлы (*.*)|*.*",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        AddGames(dialog.FileNames);
    }

    private async Task ScanGamesAsync(Button button)
    {
        var caption = button.Content;
        button.IsEnabled = false;
        button.Content = "Поиск игр…";
        try
        {
            var games = await Task.Run(() => GameScanner.Scan());
            if (games.Count == 0)
            {
                MessageBox.Show(this, "Игры Steam, Epic Games и GOG не найдены. Добавьте .exe вручную.", "Поиск игр", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var existing = new HashSet<string>(_settings.GamePaths, StringComparer.OrdinalIgnoreCase);
            var dialog = new GameScanWindow(this, games, existing);
            if (dialog.ShowDialog() == true && dialog.SelectedPaths.Count > 0) AddGames(dialog.SelectedPaths);
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Game scan", error);
            MessageBox.Show(this, error.Message, "Не удалось найти игры", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            button.Content = caption;
            button.IsEnabled = true;
        }
    }

    private void SaveExclusions(TextBox input)
    {
        var names = input.Text
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(FullscreenWatcher.NormalizeName)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        input.Text = string.Join(", ", names);
        if (names.SequenceEqual(_settings.FullscreenExclusions, StringComparer.OrdinalIgnoreCase)) return;
        _settings.FullscreenExclusions = names;
        _store.Save(_settings);
        AddHistory($"Исключения полноэкранного режима обновлены ({names.Count})", "blue");
    }

    private void SaveReturnDelay(TextBox input)
    {
        if (!TryParseNumber(input.Text, out var parsed))
        {
            input.Text = _settings.ReturnDelaySeconds.ToString(CultureInfo.InvariantCulture);
            SetFooterWarning("Задержка возврата: введите число от 0 до 30");
            return;
        }
        var value = (int)Math.Clamp(Math.Round(parsed), 0, 30);
        input.Text = value.ToString(CultureInfo.InvariantCulture);
        if (value == _settings.ReturnDelaySeconds) return;
        _settings.ReturnDelaySeconds = value;
        _store.Save(_settings);
        AddHistory($"Задержка возврата игрового профиля: {value} с", "blue");
    }

    // ---------- Настройки: расширенное управление питанием ----------

    private void BuildAdvancedPowerCard(StackPanel body)
    {
        var card = CardPanel(body, "РАСШИРЕННОЕ УПРАВЛЕНИЕ ПИТАНИЕМ");
        card.Children.Add(Paragraph("Максимальное состояние процессора в режиме «Экономия»", 14, true, "TextBrush"));
        NumberRow(card, "От сети, % (5–100)", _settings.EcoMaxStateAc.ToString(CultureInfo.InvariantCulture), box => SaveEcoLimit(box, true));
        NumberRow(card, "От батареи, % (5–100)", _settings.EcoMaxStateDc.ToString(CultureInfo.InvariantCulture), box => SaveEcoLimit(box, false));
        card.Children.Add(Paragraph(
            "100% — параметр не меняется. Если задать меньше, «Экономия» дополнительно ограничит частоту и нагрев, а «Баланс» и «Максимум» вернут 100%.",
            12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));

        card.Children.Add(Paragraph("Политика охлаждения системы", 14, true, "TextBrush", new Thickness(0, 16, 0, 0)));
        card.Children.Add(CoolingSelector("«Экономия»", _settings.CoolingEco, value => SaveCooling("eco", value)));
        card.Children.Add(CoolingSelector("«Баланс»", _settings.CoolingBalance, value => SaveCooling("balance", value)));
        card.Children.Add(CoolingSelector("«Максимум»", _settings.CoolingMax, value => SaveCooling("max", value)));
        card.Children.Add(Paragraph(
            "Активная — сначала ускоряются вентиляторы, пассивная — сначала снижается частота. На многих ноутбуках параметр скрыт или игнорируется прошивкой. Исходные значения возвращает кнопка «Восстановить настройки Windows».",
            12, false, "MutedBrush", new Thickness(0, 10, 0, 0)));
    }

    private UIElement CoolingSelector(string label, string value, Action<string> change)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        row.Children.Add(Paragraph(label, 14, false, "MutedBrush"));
        var combo = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (key, name) in new[] { ("keep", "Не менять"), ("active", "Активная"), ("passive", "Пассивная") })
            combo.Items.Add(new ComboBoxItem { Content = name, Tag = key });
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string key }) change(key);
        };
        DockPanel.SetDock(combo, Dock.Right);
        row.Children.Add(combo);
        return row;
    }

    private void SaveCooling(string preset, string value)
    {
        switch (preset)
        {
            case "eco": _settings.CoolingEco = value; break;
            case "balance": _settings.CoolingBalance = value; break;
            default: _settings.CoolingMax = value; break;
        }
        _store.Save(_settings);
        AddHistory($"Политика охлаждения для «{Presets[preset].Name}»: {CoolingName(value)}", "blue");
        if (value != "keep" && CurrentPresetKey() == preset) _ = ApplyExtrasNowAsync(PresetExtras(preset));
    }

    private void SaveEcoLimit(TextBox input, bool ac)
    {
        var old = ac ? _settings.EcoMaxStateAc : _settings.EcoMaxStateDc;
        if (!TryParseNumber(input.Text, out var parsed))
        {
            input.Text = old.ToString(CultureInfo.InvariantCulture);
            SetFooterWarning("Максимальное состояние процессора: введите число от 5 до 100");
            return;
        }
        var value = (int)Math.Clamp(Math.Round(parsed), 5, 100);
        input.Text = value.ToString(CultureInfo.InvariantCulture);
        if (value == old) return;

        var wasEnabled = _settings.EcoMaxStateAc < 100 || _settings.EcoMaxStateDc < 100;
        if (ac) _settings.EcoMaxStateAc = value;
        else _settings.EcoMaxStateDc = value;
        var enabled = _settings.EcoMaxStateAc < 100 || _settings.EcoMaxStateDc < 100;
        _store.Save(_settings);
        AddHistory($"Макс. состояние процессора в «Экономии» ({(ac ? "сеть" : "батарея")}): {value}%", "blue");

        if (wasEnabled && !enabled)
            _ = ApplyExtrasNowAsync(new PowerExtras(100, 100, null, null)); // функция выключена — возвращаем 100%
        else if (enabled && CurrentPresetKey() is { } key)
            _ = ApplyExtrasNowAsync(PresetExtras(key) with { CoolingAc = null, CoolingDc = null });
    }

    // ---------- Общие элементы настроек ----------

    private TextBox NumberRow(StackPanel parent, string label, string value, Action<TextBox> commit)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var box = new TextBox
        {
            Text = value,
            Width = 70,
            Padding = new Thickness(8),
            Margin = new Thickness(10, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        box.LostFocus += (_, _) => commit(box);
        box.KeyDown += (_, keyEvent) => { if (keyEvent.Key == Key.Enter) commit(box); };
        DockPanel.SetDock(box, Dock.Right);
        row.Children.Add(box);
        var text = Paragraph(label, 14, false, "MutedBrush");
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text);
        parent.Children.Add(row);
        return box;
    }

    /// <summary>Принимает и «85,5», и «85.5» — независимо от раскладки и языка Windows.</summary>
    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);
}
