using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CPUBoostSwitch;

/// <summary>
/// Advanced Boost Control (3.3.0): режим PERFBOOSTMODE 0–6 для каждого профиля отдельно
/// от сети (AC) и от батареи (DC), мгновенное применение изменений к активному профилю
/// и отдельный режим Boost для каждой игры из списка.
/// </summary>
public partial class MainWindow
{
    // Названия — исходный текст для локализации; на экран выводятся через PresetName().
    private static readonly IReadOnlyDictionary<string, string> PresetNames = new Dictionary<string, string>
    {
        ["eco"] = "Экономия",
        ["balance"] = "Баланс",
        ["max"] = "Максимум",
    };

    /// <summary>Профили с текущими значениями AC/DC из настроек. Порядок: eco, balance, max.</summary>
    private IReadOnlyDictionary<string, (string Name, int Ac, int Dc)> Presets => new Dictionary<string, (string Name, int Ac, int Dc)>
    {
        ["eco"] = (PresetNames["eco"], _settings.BoostEcoAc, _settings.BoostEcoDc),
        ["balance"] = (PresetNames["balance"], _settings.BoostBalanceAc, _settings.BoostBalanceDc),
        ["max"] = (PresetNames["max"], _settings.BoostMaxAc, _settings.BoostMaxDc),
    };

    /// <summary>Ключ профиля, значения которого совпадают с текущими режимами, или null.</summary>
    private string? PresetKeyFor((int Ac, int Dc) modes)
    {
        foreach (var (key, preset) in Presets)
            if ((preset.Ac, preset.Dc) == modes) return key;
        return null;
    }

    private static (string Key, string Name)[] BoostModeOptions() => new[]
    {
        ("0", L("0 — Отключён (без турбо, минимум нагрева)")),
        ("1", L("1 — Включён (стандартный буст)")),
        ("2", L("2 — Агрессивный (максимальный отклик)")),
        ("3", L("3 — Эффективный (буст только когда выгодно)")),
        ("4", L("4 — Эффективный агрессивный (быстро, но меньше нагрева)")),
        ("5", L("5 — Агрессивный, гарантированная частота (без турбо-пиков)")),
        ("6", L("6 — Эффективный агрессивный, гарантированная частота")),
    };

    private string PresetSummary(string key)
    {
        var preset = Presets[key];
        return L("От сети: {0} ({1})   ·   От батареи: {2} ({3})", ModeDescription(preset.Ac), preset.Ac, ModeDescription(preset.Dc), preset.Dc);
    }

    private void BuildProfilesPage(StackPanel body)
    {
        // Заголовок страницы уже есть в шапке окна — здесь только пояснение, без повтора.
        body.Children.Add(Paragraph(L("Выберите, как процессор будет работать от сети и батареи."), 14, false, "MutedBrush", new Thickness(0, 0, 0, 16)));
        foreach (var key in new[] { "eco", "balance", "max" })
        {
            var name = PresetName(key);
            var stack = new StackPanel();

            var row = new DockPanel();
            var apply = new Button { Style = (Style)FindResource("FlatButton"), Content = L("Применить"), Margin = new Thickness(12, 0, 0, 0) };
            apply.Click += async (_, _) => await ApplyPresetAsync(key, L("Применён профиль «{0}»", name));
            DockPanel.SetDock(apply, Dock.Right);
            row.Children.Add(apply);
            row.Children.Add(Paragraph(name, 18, true, "TextBrush"));
            stack.Children.Add(row);

            var summary = Paragraph(PresetSummary(key) + HotkeyHint(key), 14, false, "MutedBrush", new Thickness(0, 8, 0, 0));
            stack.Children.Add(summary);

            var acValue = Presets[key].Ac.ToString(CultureInfo.InvariantCulture);
            var dcValue = Presets[key].Dc.ToString(CultureInfo.InvariantCulture);
            stack.Children.Add(ChoiceRow(L("От сети (AC)"), BoostModeOptions(), acValue, value => _ = ChangePresetBoostAsync(key, true, value, summary), 360));
            stack.Children.Add(ChoiceRow(L("От батареи (DC)"), BoostModeOptions(), dcValue, value => _ = ChangePresetBoostAsync(key, false, value, summary), 360));

            body.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 10), Child = stack });
        }
        body.Children.Add(Paragraph(L("Режимы 3–6 могут не влиять на старых CPU (без HWP/CPPC)."), 12, false, "MutedBrush", new Thickness(0, 4, 0, 0)));
    }

    /// <summary>
    /// Сохраняет новый режим профиля. Если этот профиль сейчас активен, сразу применяет его,
    /// чтобы не нужно было переключать профили туда-обратно.
    /// </summary>
    private async Task ChangePresetBoostAsync(string key, bool ac, string value, TextBlock summary)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode) || mode is < 0 or > 6) return;
        var before = Presets[key];
        if ((ac ? before.Ac : before.Dc) == mode) return; // начальная установка значения списка

        var wasActive = _modes == (before.Ac, before.Dc);
        SetPresetBoost(key, ac, mode);
        _store.Save(_settings);
        summary.Text = PresetSummary(key) + HotkeyHint(key);
        AddHistory(ac
            ? L("«{0}»: режим Boost от сети — {1}", PresetName(key), mode)
            : L("«{0}»: режим Boost от батареи — {1}", PresetName(key), mode), "blue");

        if (!wasActive)
        {
            if (_modes is { } current) SelectPreset(current);
            return;
        }
        if (_gameWasRunning || _thermalActive)
        {
            SetFooterWarning(L("Сохранено, применится после выхода из игры или остывания процессора"));
            return;
        }
        await ApplyPresetAsync(key, L("Профиль «{0}» обновлён и применён", PresetName(key)), quiet: true);
    }

    private void SetPresetBoost(string key, bool ac, int mode)
    {
        switch (key, ac)
        {
            case ("eco", true): _settings.BoostEcoAc = mode; break;
            case ("eco", false): _settings.BoostEcoDc = mode; break;
            case ("balance", true): _settings.BoostBalanceAc = mode; break;
            case ("balance", false): _settings.BoostBalanceDc = mode; break;
            case ("max", true): _settings.BoostMaxAc = mode; break;
            default: _settings.BoostMaxDc = mode; break;
        }
    }

    // ---------- Режим Boost для отдельной игры ----------

    /// <summary>Есть ли у игры собственный режим (иначе используется профиль «Максимум»).</summary>
    private bool HasGameBoostMode(string? gamePath) =>
        gamePath is not null && _settings.GameBoostModes.ContainsKey(gamePath);

    /// <summary>
    /// Режимы AC/DC, которые действуют, пока запущена игра. Ручная команда (--boost) важнее игры.
    /// Собственный режим игры действует и от сети, и от батареи; без него — значения профиля
    /// «Максимум». Полноэкранные приложения (gamePath = null) всегда используют «Максимум».
    /// </summary>
    private (int Ac, int Dc) GameTarget(string? gamePath)
    {
        if (ActiveManualTarget() is { } manual) return manual;
        if (gamePath is not null && _settings.GameBoostModes.TryGetValue(gamePath, out var mode)) return (mode, mode);
        var max = Presets["max"];
        return (max.Ac, max.Dc);
    }

    private static string GameModeText(string source, int mode) =>
        $"{source} · {ModeDescription(mode)} ({mode})";

    private (string Key, string Name)[] GameBoostOptions()
    {
        var options = new List<(string Key, string Name)> { ("max", L("«{0}»", PresetName("max"))) };
        options.AddRange(BoostModeOptions().Where(option => option.Key is "2" or "4" or "5"));
        return options.ToArray();
    }

    private string GameBoostKey(string path) =>
        _settings.GameBoostModes.TryGetValue(path, out var mode) ? mode.ToString(CultureInfo.InvariantCulture) : "max";

    private void SetGameBoostMode(string path, string key)
    {
        if (GameBoostKey(path) == key) return; // начальная установка значения списка
        if (key == "max")
        {
            _settings.GameBoostModes.Remove(path);
        }
        else if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode)
                 && AppSettings.AllowedGameBoostModes.Contains(mode))
        {
            _settings.GameBoostModes[path] = mode;
        }
        else return;

        _store.Save(_settings);
        // Если эта игра сейчас запущена, новый режим применится на ближайшей проверке.
        _nextGameApplyAttempt = DateTime.MinValue;
        SetFooter(L("Сохранено"));
    }
}
