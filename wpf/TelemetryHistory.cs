using System.Windows.Media;

namespace CPUBoostSwitch;

internal sealed record TelemetrySample(DateTime Time, double? TemperatureC, double? FrequencyMhz);

/// <summary>Отметка события на графике: смена профиля, срабатывание термозащиты.</summary>
internal sealed record ChartMarker(DateTime Time, string Label, Color Color);

/// <summary>Минимум, максимум и среднее за сессию без хранения всех замеров.</summary>
internal sealed class RunningStats
{
    public int Count { get; private set; }
    public double Min { get; private set; }
    public double Max { get; private set; }
    public double Sum { get; private set; }
    public double Average => Count > 0 ? Sum / Count : 0;

    public void Add(double value)
    {
        if (!double.IsFinite(value)) return;
        if (Count == 0)
        {
            Min = value;
            Max = value;
        }
        else
        {
            if (value < Min) Min = value;
            if (value > Max) Max = value;
        }
        Sum += value;
        Count++;
    }

    public void Reset()
    {
        Count = 0;
        Min = 0;
        Max = 0;
        Sum = 0;
    }
}

/// <summary>
/// История показаний за последние 60 секунд (около 120 замеров при опросе раз в 0,5 с), отметки событий
/// и статистика за сессию. Заполняется всегда, график перерисовывается только на открытой странице.
/// </summary>
internal sealed class TelemetryHistory
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly List<TelemetrySample> _samples = new();
    private readonly List<ChartMarker> _markers = new();

    public IReadOnlyList<TelemetrySample> Samples => _samples;
    public IReadOnlyList<ChartMarker> Markers => _markers;
    public RunningStats Temperature { get; } = new();
    public RunningStats Frequency { get; } = new();
    public DateTime StatsSince { get; private set; } = DateTime.UtcNow;

    public void Add(TelemetrySample sample)
    {
        _samples.Add(sample);
        if (sample.TemperatureC is double temperature) Temperature.Add(temperature);
        if (sample.FrequencyMhz is double frequency) Frequency.Add(frequency);
        Trim(sample.Time);
    }

    public void AddMarker(string label, Color color)
    {
        var now = DateTime.UtcNow;
        _markers.Add(new ChartMarker(now, label, color));
        Trim(now);
    }

    public void ResetStats()
    {
        Temperature.Reset();
        Frequency.Reset();
        StatsSince = DateTime.UtcNow;
    }

    private void Trim(DateTime now)
    {
        var limit = now - Window - TimeSpan.FromSeconds(1);
        _samples.RemoveAll(sample => sample.Time < limit);
        _markers.RemoveAll(marker => marker.Time < limit);
    }
}
