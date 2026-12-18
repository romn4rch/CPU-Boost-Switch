using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace CPUBoostSwitch;

/// <summary>
/// Точная температура процессора через LibreHardwareMonitorLib (CPU Package у Intel,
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

    private static readonly object Sync = new();
    private static Computer? _computer;
    private static IHardware? _cpu;
    private static bool _initFailed;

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
        var readings = ReadCpuReadings(false);
        return (readings.TemperatureC, readings.TemperatureSensor);
    }

    public static CpuSensorReadings ReadCpuReadings(bool includePower)
    {
        lock (Sync)
        {
            EnsureOpen();
            if (_cpu is null) return default;
            try
            {
                _cpu.Update();
                var temperatures = _cpu.Sensors
                    .Where(sensor => sensor.SensorType == SensorType.Temperature
                                     && sensor.Value is float value && value > 1 && value < 125)
                    .ToList();

                double? temperature = null;
                string? temperatureSensor = null;
                foreach (var name in PreferredSensors)
                {
                    var match = temperatures.FirstOrDefault(sensor => string.Equals(sensor.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (match?.Value is float preferred)
                    {
                        temperature = Math.Round(preferred, 1);
                        temperatureSensor = match.Name;
                        break;
                    }
                }
                if (temperature is null && temperatures.Count > 0)
                {
                    var hottest = temperatures.OrderByDescending(sensor => sensor.Value).First();
                    temperature = Math.Round(hottest.Value!.Value, 1);
                    temperatureSensor = hottest.Name;
                }

                double? packagePower = null, tjMax = null;
                if (includePower)
                {
                    var powerSensor = _cpu.Sensors.FirstOrDefault(sensor =>
                        sensor.SensorType == SensorType.Power
                        && sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                        && sensor.Value is float power && power is >= 0 and <= 1000);
                    if (powerSensor?.Value is float watts) packagePower = Math.Round(watts, 1);

                    var tjMaxSensor = temperatures.FirstOrDefault(sensor =>
                        sensor.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase)
                        || sensor.Name.Contains("Tj Max", StringComparison.OrdinalIgnoreCase));
                    if (tjMaxSensor?.Value is float limit && limit is >= 60 and <= 125)
                        tjMax = Math.Round(limit, 1);
                }
                return new CpuSensorReadings(temperature, temperatureSensor, packagePower, tjMax);
            }
            catch (Exception error)
            {
                LastError = error.Message;
                return default;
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
    }

    /// <summary>
    /// Ставит PawnIO через winget. Если winget нет (урезанные сборки Windows) или он вернул
    /// ошибку, открывает официальную страницу загрузки PawnIO в браузере.
    /// </summary>
    public static async Task<PawnIoInstallResult> InstallPawnIoAsync()
    {
        int exitCode;
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("winget")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                }
            };
            foreach (var argument in new[]
                     {
                         "install", "--id", PawnIoWingetId, "--exact", "--silent",
                         "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
                     })
                process.StartInfo.ArgumentList.Add(argument);

            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                OpenDownloadPage();
                return PawnIoInstallResult.OpenedDownloadPage;
            }
            await Task.WhenAll(output, errors);
            exitCode = process.ExitCode;
        }
        catch (Win32Exception)
        {
            // winget не найден
            OpenDownloadPage();
            return PawnIoInstallResult.OpenedDownloadPage;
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
        OpenDownloadPage();
        return PawnIoInstallResult.OpenedDownloadPage;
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
}

internal readonly record struct CpuSensorReadings(
    double? TemperatureC, string? TemperatureSensor, double? PackagePowerW, double? TjMaxC);

internal enum PawnIoInstallResult
{
    Installed,
    OpenedDownloadPage,
}
