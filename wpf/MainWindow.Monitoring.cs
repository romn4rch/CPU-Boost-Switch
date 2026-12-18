using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CPUBoostSwitch;

/// <summary>Страница «Мониторинг»: графики за 60 секунд, отметки событий и статистика за сессию.</summary>
public partial class MainWindow
{
    // Ключ карточки (внутренний), заголовок и пояснение (исходный текст для локализации).
    private static readonly (string Key, string Title, string Note)[] MonitorCards =
    {
        ("Загрузка процессора", "Загрузка процессора", "На основе времени работы системных потоков Windows"),
        ("Датчик температуры", "Датчик температуры", "Точные датчики через LibreHardwareMonitor и PawnIO, иначе ACPI"),
        ("Мощность пакета процессора", "Мощность пакета процессора", "Мощность CPU Package по данным LibreHardwareMonitor"),
        ("Возможный троттлинг", "Возможный троттлинг", "Температура у TjMax при частоте ниже среднего за сеанс"),
        ("Источник питания", "Источник питания", "Состояние адаптера питания"),
        ("Активная схема", "Активная схема питания", "Схема питания Windows, используемая сейчас"),
        ("Режим Boost", "Режим Boost (PERFBOOSTMODE)", "0 — выключен, 1 — включён, 2 — агрессивный, 3 — эффективный, 4 — эффективный агрессивный, 5–6 — гарантированная частота"),
        ("Макс. состояние процессора", "Максимальное состояние процессора", "PROCTHROTTLEMAX активной схемы"),
        ("Политика охлаждения", "Политика охлаждения системы", "SYSCOOLPOL активной схемы"),
    };

    private readonly TelemetryHistory _telemetryHistory = new();
    private (int Ac, int Dc)? _chartModes;
    private SparklineChart? _temperatureChart;
    private SparklineChart? _frequencyChart;
    private TextBlock? _temperatureNow;
    private TextBlock? _frequencyNow;
    private TextBlock? _temperatureStats;
    private TextBlock? _frequencyStats;
    private TextBlock? _statsSince;

    private void BuildMonitoringPage(StackPanel body)
    {
        AddPageHeading(body, L("Мониторинг процессора"), L("Показания обновляются каждые 0,5 секунды. Графики показывают последние 60 секунд."));

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var reset = new Button { Content = L("Сбросить статистику"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(10, 0, 0, 0) };
        reset.Click += (_, _) =>
        {
            _telemetryHistory.ResetStats();
            UpdateMonitoringCharts();
        };
        DockPanel.SetDock(reset, Dock.Right);
        bar.Children.Add(reset);
        _statsSince = Paragraph("", 12, false, "MutedBrush");
        _statsSince.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_statsSince);
        body.Children.Add(bar);

        (_temperatureNow, _temperatureChart, _temperatureStats) = BuildChartCard(body, L("Температура"),
            L("Пунктир — смена профиля или срабатывание термозащиты."), 5, FormatCelsius);
        (_frequencyNow, _frequencyChart, _frequencyStats) = BuildChartCard(body, L("Частота"),
            L("Базовая частота × «% Processor Performance», как в диспетчере задач."), 300, FormatGhz);

        foreach (var (key, title, note) in MonitorCards)
        {
            var card = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 10) };
            var stack = new StackPanel();
            stack.Children.Add(Paragraph(L(title), 14, true, "TextBrush"));
            var value = Paragraph(L("Ожидание…"), 20, true, "AccentBrush", new Thickness(0, 5, 0, 0));
            stack.Children.Add(value);
            stack.Children.Add(Paragraph(L(note), 12, false, "MutedBrush", new Thickness(0, 4, 0, 0)));
            card.Child = stack;
            body.Children.Add(card);
            _monitorValues[key] = value;
        }

        SetMonitorValue("Активная схема", SchemeDisplayName);
        SetMonitorValue("Датчик температуры", SensorLabel(TelemetryService.LastTemperatureSource));
        UpdatePowerMonitorValues();
        UpdateMonitoringCharts();
    }

    private (TextBlock Now, SparklineChart Chart, TextBlock Stats) BuildChartCard(
        StackPanel body, string title, string note, double minimumRange, Func<double, string> format)
    {
        var card = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 10) };
        var stack = new StackPanel();

        var header = new DockPanel();
        var now = Paragraph("—", 22, true, "AccentBrush");
        now.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(now, Dock.Right);
        header.Children.Add(now);
        var caption = Paragraph(title, 14, true, "TextBrush");
        caption.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(caption);
        stack.Children.Add(header);

        var chart = new SparklineChart { Height = 110, Margin = new Thickness(0, 8, 0, 6), MinimumRange = minimumRange, FormatValue = format };
        stack.Children.Add(chart);

        var stats = Paragraph(L("Нет данных"), 13, false, "TextBrush");
        stack.Children.Add(stats);
        stack.Children.Add(Paragraph(note, 12, false, "MutedBrush", new Thickness(0, 4, 0, 0)));
        card.Child = stack;
        body.Children.Add(card);
        return (now, chart, stats);
    }

    /// <summary>Запоминает замер и перерисовывает графики, только если страница мониторинга видна.</summary>
    private void RecordTelemetry(CpuTelemetry telemetry)
    {
        _telemetryHistory.Add(new TelemetrySample(DateTime.UtcNow, telemetry.TemperatureC, telemetry.FrequencyMhz));
        if (_activePage == "monitoring" && IsVisible) UpdateMonitoringCharts();
    }

    private void UpdateMonitoringCharts()
    {
        if (_temperatureChart is null || _frequencyChart is null) return;
        var samples = _telemetryHistory.Samples;
        var last = samples.Count > 0 ? samples[^1] : null;
        if (_temperatureNow is not null) _temperatureNow.Text = last?.TemperatureC is double temperature ? FormatCelsius(temperature) : "—";
        if (_frequencyNow is not null) _frequencyNow.Text = last?.FrequencyMhz is double frequency ? FormatGhz(frequency) : "—";

        var grid = (Brush)Resources["BorderBrush"];
        var text = (Brush)Resources["MutedBrush"];
        var markers = _telemetryHistory.Markers.ToList();
        _temperatureChart.SetData(samples.Select(sample => (sample.Time, sample.TemperatureC)).ToList(), markers,
            (Brush)Resources["WarnBrush"], grid, text);
        _frequencyChart.SetData(samples.Select(sample => (sample.Time, sample.FrequencyMhz)).ToList(), markers,
            (Brush)Resources["AccentBrush"], grid, text);

        if (_temperatureStats is not null) _temperatureStats.Text = StatsText(_telemetryHistory.Temperature, FormatCelsius);
        if (_frequencyStats is not null) _frequencyStats.Text = StatsText(_telemetryHistory.Frequency, FormatGhz);
        if (_statsSince is not null)
            _statsSince.Text = L("Статистика с {0:HH:mm:ss} · замеров: {1}", _telemetryHistory.StatsSince.ToLocalTime(), _telemetryHistory.Frequency.Count);
    }

    private static string StatsText(RunningStats stats, Func<double, string> format) => stats.Count == 0
        ? L("Нет данных")
        : L("Мин {0}  ·  Сред {1}  ·  Макс {2}", format(stats.Min), format(stats.Average), format(stats.Max));

    private static string FormatCelsius(double value) => value.ToString("0", CultureInfo.CurrentCulture) + " °C";

    private static string FormatGhz(double mhz) => (mhz / 1000d).ToString("0.00", CultureInfo.CurrentCulture) + " " + L("ГГц");

    private void ReleaseMonitoringPage()
    {
        _temperatureChart = null;
        _frequencyChart = null;
        _temperatureNow = null;
        _frequencyNow = null;
        _temperatureStats = null;
        _frequencyStats = null;
        _statsSince = null;
    }

    /// <summary>
    /// Ставит отметку на графике при любой смене режима: кнопкой, горячей клавишей, автоматизацией,
    /// термозащитой или другой программой. Вызывается из UpdatePowerStateUi.
    /// </summary>
    private void NoteModesForChart()
    {
        if (_modes is not { } modes) return;
        if (_chartModes is { } previous && previous != modes)
        {
            string label;
            Color color;
            if (modes == (0, 0) && _thermalActive)
            {
                label = L("Термозащита");
                color = OsdRed;
            }
            else if (CurrentPresetKey() is { } preset)
            {
                label = PresetName(preset);
                color = preset == "eco" ? OsdBlue : OsdGreen;
            }
            else
            {
                label = $"Boost {modes.Ac}/{modes.Dc}";
                color = Color.FromRgb(0xF0, 0xAE, 0x56);
            }
            _telemetryHistory.AddMarker(label, color);
            if (_activePage == "monitoring" && IsVisible) UpdateMonitoringCharts();
        }
        _chartModes = modes;
    }
}
