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
    private List<RunningGame> _cachedRunningGames = new();
    private string? _activeGamePath;
    private string? _lastExtrasWarning;
    private sealed record RunningGame(string Path, DateTime StartedAtUtc);

    // ---------- Источники игрового режима ----------

    /// <summary>Игры из списка и (опционально) любые полноэкранные приложения включают «Максимум».</summary>
    private async Task CheckBoostSourcesAsync()
    {
        string? source = null;
        string? selectedGamePath = null;
        if (_settings.GameEnabled && _settings.GamePaths.Count > 0)
        {
            // Список процессов снимаем раз в секунду (каждый второй тик), а не каждые 0,5 с.
            if (_gameCheckCounter++ % 2 == 0)
            {
                var paths = _settings.GamePaths.ToList();
                _cachedRunningGames = await Task.Run(() => FindRunningGames(paths));
            }
            if (_cachedRunningGames.FirstOrDefault() is { } game)
            {
                selectedGamePath = game.Path;
                source = Path.GetFileName(game.Path);
            }
        }
        else
        {
            _cachedRunningGames.Clear();
        }

        if (source is null && _settings.FullscreenAuto)
        {
            var app = FullscreenWatcher.DetectFullscreenApp(_settings.FullscreenExclusions);
            if (app is not null) source = L("{0} (полноэкранный режим)", app);
        }

        if (source is not null)
        {
            _sourceGoneSince = null;
            if (!_gameWasRunning)
            {
                _gameWasRunning = true;
                _boostSource = source;
                _activeGamePath = selectedGamePath;
                _nextGameApplyAttempt = DateTime.MinValue;
                AddHistory(L("Игровой профиль: {0}", source), "blue");
                if (!_settings.OsdEnabled) Notify(L("Игровой профиль"), L("{0}. Применяю «Максимум».", source));
            }
            else if (!string.Equals(_activeGamePath, selectedGamePath, StringComparison.OrdinalIgnoreCase))
            {
                _activeGamePath = selectedGamePath;
                _boostSource = source;
                _nextGameApplyAttempt = DateTime.MinValue;
            }
            if (_settings.GameOverride is null && _scheme is not null && _modes is { } current)
            {
                var snapshot = new GameSnapshot
                {
                    Scheme = _scheme.Guid, Name = _scheme.Name, Ac = current.Ac, Dc = current.Dc, Game = source,
                    AppliedAc = current.Ac, AppliedDc = current.Dc,
                    SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                };
                snapshot.SetExtras(_extras);
                _settings.GameOverride = snapshot;
                _store.Save(_settings);
            }
            if (_settings.GameOverride is not null && !_thermalActive && !_manualBoostOverride
                && !_applyBusy && DateTime.UtcNow >= _nextGameApplyAttempt)
            {
                var target = GameBoostMode(selectedGamePath);
                if (_modes != target && await ApplyGameBoostAsync(target, source))
                    ShowOsd(L("Игровой профиль"), L("{0} — режим Boost {1}", source, target), OsdGreen);
                else if (_modes != target)
                    _nextGameApplyAttempt = DateTime.UtcNow + RetryDelay;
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
    private static List<RunningGame> FindRunningGames(IReadOnlyList<string> gamePaths)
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
        if (byName.Count == 0) return new List<RunningGame>();

        var processes = Process.GetProcesses();
        var running = new Dictionary<string, RunningGame>(StringComparer.OrdinalIgnoreCase);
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
                    {
                        if (!string.Equals(candidate.Full, full, StringComparison.OrdinalIgnoreCase)) continue;
                        var startedAt = process.StartTime.ToUniversalTime();
                        var match = new RunningGame(candidate.Original, startedAt);
                        if (!running.TryGetValue(candidate.Original, out var previous) || match.StartedAtUtc > previous.StartedAtUtc)
                            running[candidate.Original] = match;
                    }
                }
                catch { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return running.Values.OrderByDescending(game => game.StartedAtUtc).ToList();
    }

    private (int Ac, int Dc) GameBoostMode(string? gamePath)
    {
        if (gamePath is not null && _settings.GameBoostModes.TryGetValue(gamePath, out var mode))
            return (mode, mode);
        return _settings.GetBoostModes("max");
    }

    private async Task<bool> ApplyGameBoostAsync((int Ac, int Dc) modes, string source)
    {
        var snapshot = _settings.GameOverride;
        var alreadyApplied = _modes == modes;
        if (snapshot is not null)
        {
            snapshot.AppliedAc = modes.Ac;
            snapshot.AppliedDc = modes.Dc;
            snapshot.Game = source;
            snapshot.ApplyPending = !alreadyApplied;
            _store.Save(_settings);
        }
        var applied = await ApplyModesAsync(
            modes.Ac, modes.Dc, L("Игровой профиль ({0}): режим Boost {1}/{2}", source, modes.Ac, modes.Dc),
            quiet: true, extras: PresetExtras("max"));
        if (snapshot is not null)
        {
            if (!applied)
            {
                snapshot.AppliedAc = _modes?.Ac ?? snapshot.Ac;
                snapshot.AppliedDc = _modes?.Dc ?? snapshot.Dc;
            }
            snapshot.ApplyPending = false;
            _store.Save(_settings);
        }
        return applied;
    }

    private static bool MatchesGameOverride((int Ac, int Dc) current, GameSnapshot snapshot)
    {
        var expected = (snapshot.AppliedAc ?? 2, snapshot.AppliedDc ?? 2);
        if (current == expected) return true;
        return snapshot.ApplyPending
               && (current.Ac == snapshot.Ac || current.Ac == expected.Item1)
               && (current.Dc == snapshot.Dc || current.Dc == expected.Item2);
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
                        var modes = _settings.GetBoostModes(key);
                        desiredAc = modes.Ac;
                        desiredDc = modes.Dc;
                        desiredExtras = PresetExtras(key);
                    }
                    var schemeGuid = snapshot.Scheme;
                    var warning = await Task.Run(() =>
                    {
                        if (_manualBoostOverride || !MatchesGameOverride(PowerControl.ReadModes(schemeGuid), snapshot)) return null;
                        PowerControl.ApplyModes(schemeGuid, desiredAc, desiredDc);
                        return PowerControl.WriteExtras(schemeGuid, desiredExtras);
                    });
                    ReportExtrasWarning(warning);
                    var source = string.IsNullOrEmpty(snapshot.Game) ? _boostSource ?? L("игра") : snapshot.Game;
                    AddHistory(L("Игровой профиль завершён ({0}): восстановлен предыдущий режим", Loc.Msg(source)), "green");
                    if (_settings.OsdEnabled) ShowOsd(L("Игровой профиль завершён"), L("Предыдущий режим CPU Boost восстановлен"), OsdBlue);
                    else Notify(L("Игровой профиль завершён"), L("Предыдущий режим CPU Boost восстановлен."));
                }
                catch (Exception error) { SetFooter(L("Не удалось восстановить режим после игры: {0}", Loc.Msg(error.Message)), true); }
            }
            _settings.GameOverride = null;
            _gameWasRunning = false;
            _boostSource = null;
            _activeGamePath = null;
            _cachedRunningGames.Clear();
            _sourceGoneSince = null;
            _lastAutoKey = null;
            _nextGameApplyAttempt = DateTime.MinValue;
            _store.Save(_settings);
            await RefreshPowerStateAsync();
        }
        finally { _gameRestoreBusy = false; }
        if (_pendingPreset is { } pending && !_thermalActive && !_gameWasRunning
            && !_manualBoostOverride && _settings.GameOverride is null)
        {
            _pendingPreset = null;
            await ApplyPresetAsync(pending);
        }
    }

    private async Task RecoverGameOverrideAsync()
    {
        var snapshot = _settings.GameOverride;
        if (snapshot is null) return;
        if (_settings.GameEnabled && _settings.GamePaths.Count > 0)
        {
            var paths = _settings.GamePaths.ToList();
            if ((await Task.Run(() => FindRunningGames(paths))).Count > 0)
            {
                _gameWasRunning = true;
                return;
            }
        }
        try
        {
            var warning = await Task.Run(() =>
            {
                if (!MatchesGameOverride(PowerControl.ReadModes(snapshot.Scheme), snapshot)) return null;
                PowerControl.ApplyModes(snapshot.Scheme, snapshot.Ac, snapshot.Dc);
                return PowerControl.WriteExtras(snapshot.Scheme, snapshot.Extras);
            });
            ReportExtrasWarning(warning);
            _settings.GameOverride = null;
            _store.Save(_settings);
            AddHistory(L("Восстановлен профиль после незавершённого игрового режима"), "yellow");
        }
        catch (Exception error) { SetFooter(L("Восстановление игрового профиля: {0}", Loc.Msg(error.Message)), true); }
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
        AddHistory(Loc.Msg(warning), "yellow");
    }

    private string? CurrentPresetKey()
    {
        if (_modes is not { } modes) return null;
        if (_settings.GetBoostModes(_settings.LastPreset) == modes) return _settings.LastPreset;
        if (_settings.AutoPower && _lastPowerSource is { } onAc)
        {
            var automaticPreset = onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile;
            if (_settings.GetBoostModes(automaticPreset) == modes) return automaticPreset;
        }
        return new[] { "eco", "balance", "max" }.FirstOrDefault(key => _settings.GetBoostModes(key) == modes);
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
            SetFooter(L("Дополнительные параметры питания: {0}", Loc.Msg(error.Message)), true);
        }
    }

    private void UpdatePowerMonitorValues()
    {
        if (_modes is { } modes)
            SetMonitorValue("Режим Boost", L("Сеть: {0} ({1}) · Батарея: {2} ({3})", ModeDescription(modes.Ac), modes.Ac, ModeDescription(modes.Dc), modes.Dc));
        var extras = _extras ?? PowerExtras.None;
        SetMonitorValue("Макс. состояние процессора", extras.ThrottleAc is null && extras.ThrottleDc is null
            ? L("Нет данных")
            : L("Сеть: {0} · Батарея: {1}", Percent(extras.ThrottleAc), Percent(extras.ThrottleDc)));
        SetMonitorValue("Политика охлаждения", extras.CoolingAc is null && extras.CoolingDc is null
            ? L("Недоступна на этом устройстве")
            : L("Сеть: {0} · Батарея: {1}", CoolingValueName(extras.CoolingAc), CoolingValueName(extras.CoolingDc)));
    }

    private static string Percent(int? value) => value is { } number ? $"{number}%" : "—";

    private static string CoolingValueName(int? value) => value switch
    {
        1 => L("активная"),
        0 => L("пассивная"),
        _ => "—",
    };

    private static string CoolingName(string value) => value switch
    {
        "active" => L("активная"),
        "passive" => L("пассивная"),
        _ => L("не менять"),
    };

    // ---------- Настройки: термозащита ----------

    private void BuildThermalCard(StackPanel body)
    {
        var card = CardPanel(body, L("ТЕМПЕРАТУРНАЯ ЗАЩИТА"));
        var thermal = MakeCheckBox(L("Временно выключать Boost при высокой температуре"), _settings.ThermalEnabled);
        thermal.Checked += (_, _) => { _settings.ThermalEnabled = true; _thermalSensorWarned = false; _store.Save(_settings); AddHistory(L("Защита по температуре включена"), "yellow"); };
        thermal.Unchecked += async (_, _) =>
        {
            _settings.ThermalEnabled = false;
            _store.Save(_settings);
            AddHistory(L("Защита по температуре выключена"), "blue");
            if (_thermalActive) await RestoreThermalOverridesAsync();
        };
        card.Children.Add(thermal);

        TextBox? limitBox = null;
        TextBox? restoreBox = null;
        void Commit(TextBox _)
        {
            if (limitBox is not null && restoreBox is not null) SaveThermalLimits(limitBox, restoreBox);
        }
        limitBox = NumberRow(card, L("Выключать Boost при, °C (60–105)"), FormatLimit(_settings.ThermalLimit), Commit);
        restoreBox = NumberRow(card, L("Возвращать Boost после остывания до, °C"), FormatLimit(_settings.ThermalRestore), Commit);
        card.Children.Add(Paragraph(
            L("Два порога защищают от «качелей»: Boost выключается на первом и возвращается только после остывания до второго."),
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
            SetFooterWarning(L("Порог выключения: введите число от 60 до 105"));

        if (TryParseNumber(restoreBox.Text, out var newRestore) && newRestore >= 50 && newRestore < limit)
        {
            restore = Math.Round(newRestore, 1);
        }
        else
        {
            if (restore >= limit) restore = Math.Max(50, limit - 10);
            SetFooterWarning(L("Порог возврата должен быть от 50 °C и ниже порога выключения ({0} °C)", FormatLimit(limit)));
        }

        limitBox.Text = FormatLimit(limit);
        restoreBox.Text = FormatLimit(restore);
        if (Math.Abs(limit - oldLimit) < 0.05 && Math.Abs(restore - oldRestore) < 0.05) return;
        _settings.ThermalLimit = limit;
        _settings.ThermalRestore = restore;
        _store.Save(_settings);
        AddHistory(L("Температурная защита: выключение при {0} °C, возврат при {1} °C", FormatLimit(limit), FormatLimit(restore)), "blue");
    }

    // ---------- Настройки: игровой профиль ----------

    private void BuildGameCard(StackPanel body)
    {
        var card = CardPanel(body, L("ИГРОВОЙ ПРОФИЛЬ"));
        var game = MakeCheckBox(L("Включать «Максимум», пока запущена игра из списка"), _settings.GameEnabled);
        game.Checked += (_, _) => { _settings.GameEnabled = true; _store.Save(_settings); AddHistory(L("Игровой профиль включён"), "blue"); };
        game.Unchecked += async (_, _) =>
        {
            _settings.GameEnabled = false;
            _cachedRunningGames.Clear();
            _store.Save(_settings);
            AddHistory(L("Игровой профиль выключен"), "blue");
            if (_gameWasRunning || _settings.GameOverride is not null) await FinishGameProfileAsync();
        };
        card.Children.Add(game);

        _gameListPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        card.Children.Add(_gameListPanel);
        RenderGameList();

        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var browse = new Button { Content = L("Добавить .exe"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 6) };
        browse.Click += (_, _) => BrowseGames();
        var scan = new Button { Content = L("Найти игры (Steam, Epic, GOG)"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 0, 6) };
        scan.Click += async (_, _) => await ScanGamesAsync(scan);
        actions.Children.Add(browse);
        actions.Children.Add(scan);
        card.Children.Add(actions);

        var fullscreen = MakeCheckBox(L("Включать «Максимум» для любого полноэкранного приложения"), _settings.FullscreenAuto);
        fullscreen.Margin = new Thickness(0, 16, 0, 0);
        fullscreen.Checked += (_, _) => { _settings.FullscreenAuto = true; _store.Save(_settings); AddHistory(L("Авто-режим для полноэкранных приложений включён"), "blue"); };
        fullscreen.Unchecked += (_, _) => { _settings.FullscreenAuto = false; _store.Save(_settings); AddHistory(L("Авто-режим для полноэкранных приложений выключен"), "blue"); };
        card.Children.Add(fullscreen);
        card.Children.Add(Paragraph(
            L("Исключения — имена процессов через запятую. Браузеры и плееры уже в списке, чтобы видео на весь экран не включало «Максимум»."),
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
            Content = L("Сбросить исключения"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            _settings.FullscreenExclusions = new List<string>(AppSettings.DefaultFullscreenExclusions);
            _store.Save(_settings);
            exclusions.Text = string.Join(", ", _settings.FullscreenExclusions);
            AddHistory(L("Исключения полноэкранного режима сброшены"), "blue");
        };
        card.Children.Add(reset);

        NumberRow(card, L("Задержка возврата после закрытия игры или Alt+Tab, с (0–30)"),
            _settings.ReturnDelaySeconds.ToString(CultureInfo.InvariantCulture), SaveReturnDelay);
    }

    private void RenderGameList()
    {
        if (_gameListPanel is null) return;
        _gameListPanel.Children.Clear();
        if (_settings.GamePaths.Count == 0)
        {
            _gameListPanel.Children.Add(Paragraph(L("Список игр пуст. Добавьте .exe вручную или найдите установленные игры."), 13, false, "MutedBrush"));
            return;
        }
        foreach (var path in _settings.GamePaths.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            var remove = new Button
            {
                Content = L("Удалить"),
                Style = (Style)FindResource("FlatButton"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            remove.Click += (_, _) => RemoveGame(path);
            var options = new[]
            {
                ("", L("Профиль «Максимум» (по умолчанию)")),
                ("2", L("2 — Агрессивный")),
                ("4", L("4 — Эффективный агрессивный")),
                ("5", L("5 — Агрессивный, гарантированная частота")),
            };
            var combo = new ComboBox
            {
                Width = 290,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var (key, label) in options)
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = key });
            var selected = _settings.GameBoostModes.TryGetValue(path, out var mode)
                ? mode.ToString(CultureInfo.InvariantCulture)
                : "";
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selected));
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem { Tag: string value })
                    SaveGameBoostMode(path, value);
            };
            controls.Children.Add(combo);
            controls.Children.Add(remove);
            DockPanel.SetDock(controls, Dock.Right);
            row.Children.Add(controls);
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
        _cachedRunningGames.Clear();
        _store.Save(_settings);
        AddHistory(L("Добавлено игр в игровой профиль: {0}", added), "blue");
        NavigateTo("settings");
    }

    private void RemoveGame(string path)
    {
        if (!_settings.GamePaths.Remove(path)) return;
        _settings.GameBoostModes.Remove(path);
        _cachedRunningGames.Clear();
        _store.Save(_settings);
        AddHistory(L("Удалена игра из профиля: {0}", Path.GetFileName(path)), "blue");
        RenderGameList();
    }

    private void SaveGameBoostMode(string path, string value)
    {
        if (value.Length == 0) _settings.GameBoostModes.Remove(path);
        else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode) && mode is 2 or 4 or 5)
            _settings.GameBoostModes[path] = mode;
        else return;
        _store.Save(_settings);
        AddHistory(L("Сохранён режим игры: {0}", Path.GetFileNameWithoutExtension(path)), "blue");
        if (string.Equals(_activeGamePath, path, StringComparison.OrdinalIgnoreCase)
            && !_thermalActive && !_manualBoostOverride && !_applyBusy)
            _ = ApplyGameBoostAsync(GameBoostMode(path), _boostSource ?? Path.GetFileName(path));
    }

    private void BrowseGames()
    {
        var dialog = new OpenFileDialog
        {
            Title = L("Выберите исполняемые файлы игр"),
            Filter = L("Приложения Windows (*.exe)|*.exe|Все файлы (*.*)|*.*"),
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        AddGames(dialog.FileNames);
    }

    private async Task ScanGamesAsync(Button button)
    {
        var caption = button.Content;
        button.IsEnabled = false;
        button.Content = L("Поиск игр…");
        try
        {
            var games = await Task.Run(() => GameScanner.Scan());
            if (games.Count == 0)
            {
                MessageBox.Show(this, L("Игры Steam, Epic Games и GOG не найдены. Добавьте .exe вручную."), L("Поиск игр"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var existing = new HashSet<string>(_settings.GamePaths, StringComparer.OrdinalIgnoreCase);
            var dialog = new GameScanWindow(this, games, existing);
            if (dialog.ShowDialog() == true && dialog.SelectedPaths.Count > 0) AddGames(dialog.SelectedPaths);
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Game scan", error);
            MessageBox.Show(this, Loc.Msg(error.Message), L("Не удалось найти игры"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
        AddHistory(L("Исключения полноэкранного режима обновлены ({0})", names.Count), "blue");
    }

    private void SaveReturnDelay(TextBox input)
    {
        if (!TryParseNumber(input.Text, out var parsed))
        {
            input.Text = _settings.ReturnDelaySeconds.ToString(CultureInfo.InvariantCulture);
            SetFooterWarning(L("Задержка возврата: введите число от 0 до 30"));
            return;
        }
        var value = (int)Math.Clamp(Math.Round(parsed), 0, 30);
        input.Text = value.ToString(CultureInfo.InvariantCulture);
        if (value == _settings.ReturnDelaySeconds) return;
        _settings.ReturnDelaySeconds = value;
        _store.Save(_settings);
        AddHistory(L("Задержка возврата игрового профиля: {0} с", value), "blue");
    }

    // ---------- Настройки: расширенное управление питанием ----------

    private void BuildAdvancedPowerCard(StackPanel body)
    {
        var card = CardPanel(body, L("РАСШИРЕННОЕ УПРАВЛЕНИЕ ПИТАНИЕМ"));
        card.Children.Add(Paragraph(L("Режим Boost для профилей (PERFBOOSTMODE)"), 14, true, "TextBrush"));
        foreach (var preset in new[] { "eco", "balance", "max" })
        {
            card.Children.Add(Paragraph(L("«{0}»", PresetName(preset)), 13, true, "TextBrush", new Thickness(0, 10, 0, 0)));
            var modes = _settings.GetBoostModes(preset);
            card.Children.Add(BoostModeSelector(preset, true, modes.Ac));
            card.Children.Add(BoostModeSelector(preset, false, modes.Dc));
        }
        card.Children.Add(Paragraph(
            L("Режимы 3–6 могут не влиять на старых CPU (без HWP/CPPC)."),
            12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));

        card.Children.Add(Paragraph(L("Максимальное состояние процессора в режиме «Экономия»"), 14, true, "TextBrush"));
        NumberRow(card, L("От сети, % (5–100)"), _settings.EcoMaxStateAc.ToString(CultureInfo.InvariantCulture), box => SaveEcoLimit(box, true));
        NumberRow(card, L("От батареи, % (5–100)"), _settings.EcoMaxStateDc.ToString(CultureInfo.InvariantCulture), box => SaveEcoLimit(box, false));
        card.Children.Add(Paragraph(
            L("100% — параметр не меняется. Если задать меньше, «Экономия» дополнительно ограничит частоту и нагрев, а «Баланс» и «Максимум» вернут 100%."),
            12, false, "MutedBrush", new Thickness(0, 8, 0, 0)));

        card.Children.Add(Paragraph(L("Политика охлаждения системы"), 14, true, "TextBrush", new Thickness(0, 16, 0, 0)));
        card.Children.Add(CoolingSelector("eco", _settings.CoolingEco));
        card.Children.Add(CoolingSelector("balance", _settings.CoolingBalance));
        card.Children.Add(CoolingSelector("max", _settings.CoolingMax));
        card.Children.Add(Paragraph(
            L("Активная — сначала ускоряются вентиляторы, пассивная — сначала снижается частота. На многих ноутбуках параметр скрыт или игнорируется прошивкой. Исходные значения возвращает кнопка «Восстановить настройки Windows»."),
            12, false, "MutedBrush", new Thickness(0, 10, 0, 0)));
    }

    private UIElement BoostModeSelector(string preset, bool ac, int selected)
    {
        var options = new[]
        {
            (0, L("0 — Выключен (экономия)")),
            (1, L("1 — Включён (обычный)")),
            (2, L("2 — Агрессивный (быстрый, больше нагрев)")),
            (3, L("3 — Эффективный (экономия энергии)")),
            (4, L("4 — Эффективный агрессивный (быстро, меньше нагрева)")),
            (5, L("5 — Агрессивный, гарантированная частота (без турбо-пиков)")),
            (6, L("6 — Эффективный агрессивный, гарантированная частота")),
        };
        return ChoiceRow(L(ac ? "От сети (AC)" : "От батареи (DC)"),
            options.Select(option => (option.Item1.ToString(CultureInfo.InvariantCulture), option.Item2)).ToArray(),
            selected.ToString(CultureInfo.InvariantCulture),
            value => SaveBoostMode(preset, ac, int.Parse(value, CultureInfo.InvariantCulture)), 360);
    }

    private void SaveBoostMode(string preset, bool ac, int value)
    {
        var hasOverride = _settings.GameOverride is not null || _thermalActive || _manualBoostOverride;
        var activePreset = hasOverride
            ? _settings.LastPreset
            : CurrentPresetKey() ?? (_settings.AutoPower && _lastPowerSource is { } onAc
                ? (onAc ? _settings.AutoAcProfile : _settings.AutoDcProfile)
                : _settings.LastPreset);
        var active = activePreset == preset;
        var current = _settings.GetBoostModes(preset);
        if ((ac ? current.Ac : current.Dc) == value) return;
        _settings.BoostModes[preset] = new BoostModePair
        {
            Ac = ac ? value : current.Ac,
            Dc = ac ? current.Dc : value,
        };
        _store.Save(_settings);
        AddHistory(L("Сохранён режим Boost для «{0}» ({1}): {2}", PresetName(preset), ac ? "AC" : "DC", value), "blue");
        if (!active) return;
        if (hasOverride)
        {
            _pendingPreset = preset;
            AddHistory(L("Сохранено, применится после выхода из игры"), "yellow");
            return;
        }
        var modes = _settings.GetBoostModes(preset);
        _ = ApplyModesAsync(modes.Ac, modes.Dc, L("Обновлён режим Boost профиля «{0}»", PresetName(preset)),
            preset, quiet: true, extras: PresetExtras(preset));
    }

    private UIElement CoolingSelector(string preset, string value)
    {
        var options = new[] { ("keep", L("Не менять")), ("active", L("Активная")), ("passive", L("Пассивная")) };
        return ChoiceRow(L("«{0}»", PresetName(preset)), options, value, key => SaveCooling(preset, key));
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
        AddHistory(L("Политика охлаждения для «{0}»: {1}", PresetName(preset), CoolingName(value)), "blue");
        if (value != "keep" && CurrentPresetKey() == preset) _ = ApplyExtrasNowAsync(PresetExtras(preset));
    }

    private void SaveEcoLimit(TextBox input, bool ac)
    {
        var old = ac ? _settings.EcoMaxStateAc : _settings.EcoMaxStateDc;
        if (!TryParseNumber(input.Text, out var parsed))
        {
            input.Text = old.ToString(CultureInfo.InvariantCulture);
            SetFooterWarning(L("Максимальное состояние процессора: введите число от 5 до 100"));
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
        AddHistory(ac
            ? L("Макс. состояние процессора в «Экономии» (сеть): {0}%", value)
            : L("Макс. состояние процессора в «Экономии» (батарея): {0}%", value), "blue");

        if (wasEnabled && !enabled)
            _ = ApplyExtrasNowAsync(new PowerExtras(100, 100, null, null)); // функция выключена — возвращаем 100%
        else if (enabled && CurrentPresetKey() is { } key)
            _ = ApplyExtrasNowAsync(PresetExtras(key) with { CoolingAc = null, CoolingDc = null });
    }

    // ---------- Общие элементы настроек ----------

    /// <summary>Строка «подпись — поле для числа». Подпись занимает оставшуюся ширину и переносится.</summary>
    private TextBox NumberRow(StackPanel parent, string label, string value, Action<TextBox> commit)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var box = new TextBox
        {
            Text = value,
            Width = 70,
            Padding = new Thickness(8),
            Margin = new Thickness(10, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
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
