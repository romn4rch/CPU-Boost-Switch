using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace CPUBoostSwitch;

/// <summary>
/// Точная температура и мощность процессора через LibreHardwareMonitorLib (CPU Package у Intel,
/// Tctl/Tdie у AMD). Для доступа к датчикам нужен подписанный драйвер PawnIO, который
/// пользователь ставит по желанию. Без него возвращается null — и вызывающий код берёт ACPI.
/// Объект Computer создаётся один раз; на каждом тике вызывается только Update() процессора.
/// </summary>
internal static class SensorService
{
    private const string PawnIoDevice = @"\\?\GLOBALROOT\Device\PawnIO";
    private const string PawnIoWingetId = "namazso.PawnIO";
    private const uint OpenExisting = 3;
    private const uint FileShareReadWrite = 0x1 | 0x2;

    // Приоритет датчиков: Intel — CPU Package; AMD — Tctl/Tdie.
    private static readonly string[] PreferredSensors =
    {
        "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Tdie", "Core (Tctl)", "Tctl", "Core Max", "Core Average",
    };

    // Мощность: Intel — «CPU Package», AMD — «Package».
    private static readonly string[] PreferredPowerSensors = { "CPU Package", "Package" };

    private static readonly object Sync = new();
    private static Computer? _computer;
    private static IHardware? _cpu;
    private static bool _initFailed;
    private static DateTime _lastUpdate = DateTime.MinValue;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFile(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Последняя ошибка инициализации библиотеки (для подсказки в настройках).</summary>
    public static string? LastError { get; private set; }

    /// <summary>Установлен и запущен ли драйвер PawnIO.</summary>
    public static bool IsPawnIoInstalled()
    {
        var handle = CreateFile(PawnIoDevice, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
        CloseHandle(handle);
        return true;
    }

    public static (double? Celsius, string? Sensor) ReadCpuTemperature()
    {
        lock (Sync)
        {
            EnsureOpen();
            if (_cpu is null) return (null, null);
            try
            {
                _cpu.Update();
                _lastUpdate = DateTime.UtcNow;
                var temperatures = _cpu.Sensors
                    .Where(sensor => sensor.SensorType == SensorType.Temperature
                                     && sensor.Value is float value && value > 1 && value < 125)
                    .ToList();
                if (temperatures.Count == 0) return (null, null);

                foreach (var name in PreferredSensors)
                {
                    var match = temperatures.FirstOrDefault(sensor => string.Equals(sensor.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (match?.Value is float preferred) return (Math.Round(preferred, 1), match.Name);
                }
                var hottest = temperatures.OrderByDescending(sensor => sensor.Value).First();
                return (Math.Round(hottest.Value!.Value, 1), hottest.Name);
            }
            catch (Exception error)
            {
                LastError = error.Message;
                return (null, null);
            }
        }
    }

    /// <summary>
    /// Мощность CPU Package (Вт) и минимальный запас до TjMax (°C, датчики Intel «Distance to TjMax»).
    /// Любое значение может быть null, если датчика нет. Update() не вызывается повторно, если
    /// показания уже обновлялись за последнюю секунду (например, при чтении температуры).
    /// </summary>
    public static (double? Watts, double? TjMaxHeadroom) ReadCpuPower()
    {
        lock (Sync)
        {
            EnsureOpen();
            if (_cpu is null) return (null, null);
            try
            {
                if (DateTime.UtcNow - _lastUpdate > TimeSpan.FromSeconds(1))
                {
                    _cpu.Update();
                    _lastUpdate = DateTime.UtcNow;
                }

                var power = _cpu.Sensors
                    .Where(sensor => sensor.SensorType == SensorType.Power
                                     && sensor.Value is float value && value > 0 && value < 1000)
                    .ToList();
                double? watts = null;
                var package = PreferredPowerSensors
                    .Select(name => power.FirstOrDefault(sensor => string.Equals(sensor.Name, name, StringComparison.OrdinalIgnoreCase)))
                    .FirstOrDefault(sensor => sensor is not null)
                    ?? power.FirstOrDefault(sensor => sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase));
                if (package?.Value is float packageWatts) watts = Math.Round(packageWatts, 1);

                var distances = _cpu.Sensors
                    .Where(sensor => sensor.SensorType == SensorType.Temperature
                                     && sensor.Name.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase)
                                     && sensor.Value is float value && value >= 0 && value < 150)
                    .Select(sensor => (double)sensor.Value!.Value)
                    .ToList();
                double? headroom = distances.Count > 0 ? distances.Min() : null;
                return (watts, headroom);
            }
            catch (Exception error)
            {
                LastError = error.Message;
                return (null, null);
            }
        }
    }

    /// <summary>Переоткрывает библиотеку, например после установки PawnIO.</summary>
    public static void Reinitialize()
    {
        lock (Sync)
        {
            CloseCore();
            _initFailed = false;
            LastError = null;
        }
    }

    public static void Close()
    {
        lock (Sync) CloseCore();
    }

    private static void EnsureOpen()
    {
        if (_computer is not null || _initFailed) return;
        try
        {
            // Только процессор: GPU, материнская плата, диски и сеть не инициализируются.
            var computer = new Computer { IsCpuEnabled = true };
            computer.Open();
            _computer = computer;
            _cpu = computer.Hardware.FirstOrDefault(hardware => hardware.HardwareType == HardwareType.Cpu);
        }
        catch (Exception error)
        {
            _initFailed = true;
            LastError = error.Message;
            App.WriteCrashLog("Sensors", error);
        }
    }

    private static void CloseCore()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
        _cpu = null;
        _lastUpdate = DateTime.MinValue;
    }

    internal static ProcessStartInfo? PawnIoStart(string? trustedClient)
    {
        if (trustedClient == null || !Path.IsPathFullyQualified(trustedClient)) return null;
        return new ProcessStartInfo(trustedClient)
        {
            WorkingDirectory = Path.GetDirectoryName(trustedClient)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList =
            {
                "install", "--id", PawnIoWingetId, "--exact", "--source", "winget", "--silent",
                "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"
            }
        };
    }

    public static async Task<PawnIoInstallResult> InstallPawnIoAsync()
    {
        int exitCode;
        try
        {
            var start = PawnIoStart(TrustedWinGet.Resolve());
            if (start == null) return PawnIoInstallResult.Manual;
            using var process = new Process { StartInfo = start };
            using (File.Open(start.FileName, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!process.Start()) return PawnIoInstallResult.Manual;
            }
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return PawnIoInstallResult.Manual;
            }
            await Task.WhenAll(output, errors);
            exitCode = process.ExitCode;
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException
            or System.Security.SecurityException or NotSupportedException)
        {
            return PawnIoInstallResult.Manual;
        }

        // Драйвер может стартовать не мгновенно.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (IsPawnIoInstalled())
            {
                Reinitialize();
                return PawnIoInstallResult.Installed;
            }
            await Task.Delay(500);
        }

        App.WriteCrashLog("PawnIO", new InvalidOperationException($"winget завершился с кодом {exitCode}, драйвер не обнаружен."));
        return PawnIoInstallResult.Manual;
    }

    public static void OpenDownloadPage()
    {
        try
        {
            var page = new UriBuilder("https", "pawnio" + ".eu").Uri.ToString();
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }
        catch { }
    }

    internal static Task<PawnIoInstallResult>? ConfirmInstallation(bool accepted, Func<Task<PawnIoInstallResult>> install)
        => accepted ? install() : null;
}

internal enum PawnIoInstallResult
{
    Installed,
    Manual,
}
