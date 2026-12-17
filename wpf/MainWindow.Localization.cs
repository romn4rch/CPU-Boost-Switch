using System.Windows;
using System.Windows.Controls;
using WinForms = System.Windows.Forms;

namespace CPUBoostSwitch;

/// <summary>Язык интерфейса: короткие функции перевода, меню трея и переключение языка на лету.</summary>
public partial class MainWindow
{
    private static string L(string source) => Loc.T(source);

    private static string L(string source, params object?[] args) => Loc.F(source, args);

    private static string PresetName(string key) => L(Presets[key].Name);

    private static string PageTitleFor(string page) => page switch
    {
        "home" => L("Главная"),
        "profiles" => L("Профили"),
        "settings" => L("Настройки"),
        "monitoring" => L("Мониторинг"),
        "history" => L("Журнал"),
        _ => L("О программе"),
    };

    /// <summary>Перестраивает меню трея на текущем языке.</summary>
    private void BuildTrayMenu()
    {
        if (_tray is null) return;
        var previous = _tray.ContextMenuStrip;
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(L("Включить CPU Boost"), null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("max", L("Включён из системного трея")))));
        menu.Items.Add(L("Выключить CPU Boost"), null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("eco", L("Выключен из системного трея")))));
        menu.Items.Add(PresetName("balance"), null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ApplyPresetAsync("balance", L("Выбран профиль «Баланс» из трея")))));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(L("Открыть CPU Boost Switch"), null, (_, _) => Dispatcher.Invoke(ShowWindow));
        menu.Items.Add(L("Выход"), null, (_, _) => Dispatcher.Invoke(ExitApplication));
        _tray.ContextMenuStrip = menu;
        previous?.Dispose();
    }

    /// <summary>
    /// Применяет язык без перезапуска: статичные тексты окна, меню трея, карточка состояния и текущая
    /// страница (страницы строятся кодом заново). Записи журнала остаются на языке,
    /// на котором они были сделаны.
    /// </summary>
    private void ApplyLanguage()
    {
        Loc.SetLanguage(_settings.Language);
        Loc.TranslateTree(this);
        if (_homePage is not null) Loc.TranslateTree(_homePage);
        BuildTrayMenu();
        UpdatePowerStateUi();
        UpdateTray();
        PageTitle.Text = PageTitleFor(_activePage);
        if (_activePage != "home") NavigateTo(_activePage);
        if (_lastTelemetry is { } telemetry) ShowTelemetry(telemetry);
    }

    private void BuildLanguageRow(StackPanel card)
    {
        var options = new List<(string Key, string Name)> { (Loc.Auto, L("Как в системе")) };
        options.AddRange(Loc.Available.Select(item => (item.Code, item.Name)));
        card.Children.Add(ChoiceRow("Язык / Language", options.ToArray(), _settings.Language, value =>
        {
            if (value == _settings.Language) return;
            _settings.Language = value;
            _store.Save(_settings);
            // Страница настроек перестраивается целиком — делаем это после обработки события списка.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyLanguage();
                var name = Loc.Available.FirstOrDefault(item => item.Code == Loc.Current).Name ?? Loc.Current;
                var message = L("Язык интерфейса: {0}", name);
                AddHistory(message, "blue");
                SetFooter(message);
            }));
        }, 220));
    }
}
