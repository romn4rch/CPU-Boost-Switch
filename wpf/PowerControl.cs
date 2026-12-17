using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CPUBoostSwitch;

internal static class PowerControl
{
    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string BoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
    private const int CommandTimeoutMs = 8000;
    private static readonly Regex GuidPattern = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);
    private static readonly Regex HexPattern = new(@"0x([0-9a-fA-F]{8})", RegexOptions.Compiled);
    private static readonly Encoding OemEncoding = CreateOemEncoding();

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static Encoding CreateOemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding((int)GetOEMCP()); }
        catch { return Encoding.GetEncoding(866); }
    }

    public static PowerScheme GetActiveScheme()
    {
        var output = Run("powercfg.exe", "/getactivescheme");
        var guid = GuidPattern.Match(output).Value;
        if (guid.Length == 0) throw new InvalidOperationException("Windows не вернула активную схему питания: " + output.Trim());
        var nameMatch = Regex.Match(output, @"\((.*?)\)");
        return new PowerScheme(guid.ToLowerInvariant(), nameMatch.Success ? nameMatch.Groups[1].Value.Trim() : "Схема питания Windows");
    }

    public static (int Ac, int Dc) ReadModes(string scheme)
    {
        var output = Run("powercfg.exe", $"/query {scheme} {SubProcessor} {BoostMode}");
        var values = HexPattern.Matches(output).Select(match => int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        if (values.Length < 2) throw new InvalidOperationException("Не удалось прочитать параметры CPU Boost из схемы питания.");
        return (values[^2], values[^1]);
    }

    public static (int Ac, int Dc) ApplyModes(string scheme, int ac, int dc)
    {
        var previous = ReadModes(scheme);
        try
        {
            Run("powercfg.exe", $"/setacvalueindex {scheme} {SubProcessor} {BoostMode} {ac}");
            Run("powercfg.exe", $"/setdcvalueindex {scheme} {SubProcessor} {BoostMode} {dc}");
            Run("powercfg.exe", $"/setactive {scheme}");
            var actual = ReadModes(scheme);
            if (actual != (ac, dc)) throw new InvalidOperationException($"Повторная проверка получила AC {actual.Ac} и DC {actual.Dc} вместо {ac} и {dc}.");
            return actual;
        }
        catch (Exception error)
        {
            try
            {
                Run("powercfg.exe", $"/setacvalueindex {scheme} {SubProcessor} {BoostMode} {previous.Ac}");
                Run("powercfg.exe", $"/setdcvalueindex {scheme} {SubProcessor} {BoostMode} {previous.Dc}");
                Run("powercfg.exe", $"/setactive {scheme}");
                if (ReadModes(scheme) != previous) throw new InvalidOperationException("Windows не подтвердила возврат предыдущих значений.");
            }
            catch (Exception rollback)
            {
                throw new InvalidOperationException(error.Message + "\nНе удалось вернуть предыдущие значения: " + rollback.Message, error);
            }
            throw;
        }
    }

    public static string OpenPowerSettingsUri => "ms-settings:powersleep";

    private static string Run(string executable, string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = OemEncoding,
                StandardErrorEncoding = OemEncoding,
            }
        };
        process.Start();

        // Читаем оба потока одновременно: иначе процесс может заблокироваться,
        // заполнив буфер stderr, пока мы ждём конца stdout.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(CommandTimeoutMs))
        {
            try { process.Kill(true); } catch { /* процесс уже завершился */ }
            throw new TimeoutException($"Команда {executable} выполнялась слишком долго.");
        }

        // Дожидаемся, пока потоки дочитаются до конца после выхода процесса.
        process.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();

        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
        return stdout;
    }
}

internal sealed class TelemetryService
{
    private static readonly object TimesLock = new();
    private static (ulong Idle, ulong Kernel, ulong User)? _previousTimes;

    private static readonly object WmiLock = new();
    private static ManagementScope? _cimScope;
    private static ManagementScope? _wmiScope;
    private static bool _thermalUnsupported;
    private static bool _performanceUnsupported;
    private static (double? FrequencyMhz, double? TemperatureC) _lastWmi;

    private static readonly ObjectQuery CpuQuery =
        new("SELECT CurrentClockSpeed, MaxClockSpeed FROM Win32_Processor");
    // «% Processor Performance» — тот же счётчик, по которому диспетчер задач считает
    // реальную частоту с учётом Boost. Имена WMI-классов не локализуются.
    private static readonly ObjectQuery PerformanceQuery =
        new("SELECT PercentProcessorPerformance FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'");
    private static readonly ObjectQuery ThermalQuery =
        new("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static async Task<CpuTelemetry> ReadAsync()
    {
        var load = ReadLoad();
        var onAc = ReadOnAc();
        var (frequency, temperature) = await Task.Run(ReadWmi).ConfigureAwait(false);
        return new CpuTelemetry(load, frequency, temperature, onAc);
    }

    /// <summary>Источник питания без WMI и без внешних процессов.</summary>
    public static bool? ReadOnAc()
    {
        if (!GetSystemPowerStatus(out var power)) return null;
        return power.AcLineStatus switch { 0 => false, 1 => true, _ => null };
    }

    public static (double? FrequencyMhz, double? TemperatureC) ReadWmi()
    {
        // Если предыдущий опрос ещё идёт (тики по 500 мс), не ставим запросы в очередь,
        // а возвращаем последние известные значения.
        if (!Monitor.TryEnter(WmiLock)) return _lastWmi;
        try
        {
            _lastWmi = (ReadFrequency(), ReadTemperature());
            return _lastWmi;
        }
        finally { Monitor.Exit(WmiLock); }
    }

    private static double? ReadFrequency()
    {
        try
        {
            _cimScope ??= Connect(@"\\.\root\cimv2");
            double currentSum = 0, maxSum = 0;
            int currentCount = 0, maxCount = 0;
            using (var searcher = new ManagementObjectSearcher(_cimScope, CpuQuery))
            using (var results = searcher.Get())
            {
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        if (item["CurrentClockSpeed"] is { } current)
                        {
                            var mhz = Convert.ToDouble(current, CultureInfo.InvariantCulture);
                            if (mhz > 0) { currentSum += mhz; currentCount++; }
                        }
                        if (item["MaxClockSpeed"] is { } max)
                        {
                            var mhz = Convert.ToDouble(max, CultureInfo.InvariantCulture);
                            if (mhz > 0) { maxSum += mhz; maxCount++; }
                        }
                    }
                }
            }

            // CurrentClockSpeed на многих ПК всегда равен базовой частоте и не показывает Boost.
            // Реальная частота = базовая × «% Processor Performance» / 100.
            if (maxCount > 0 && ReadProcessorPerformance() is double percent && percent > 0)
                return Math.Round(maxSum / maxCount * percent / 100d, 0);
            return currentCount > 0 ? Math.Round(currentSum / currentCount, 0) : null;
        }
        catch
        {
            _cimScope = null; // переподключимся на следующем тике
            return null;
        }
    }

    private static double? ReadProcessorPerformance()
    {
        if (_performanceUnsupported || _cimScope is null) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher(_cimScope, PerformanceQuery);
            using var results = searcher.Get();
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (item["PercentProcessorPerformance"] is { } raw)
                        return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                }
            }
            return null;
        }
        catch (ManagementException e) when (e.ErrorCode is ManagementStatus.NotSupported
                                                        or ManagementStatus.InvalidClass
                                                        or ManagementStatus.InvalidQuery)
        {
            _performanceUnsupported = true; // счётчика нет: используем CurrentClockSpeed
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadTemperature()
    {
        if (_thermalUnsupported) return null;
        try
        {
            _wmiScope ??= Connect(@"\\.\root\wmi");
            using var searcher = new ManagementObjectSearcher(_wmiScope, ThermalQuery);
            using var results = searcher.Get();

            double sum = 0; int count = 0;
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (item["CurrentTemperature"] is { } raw)
                    {
                        // Значение в десятых долях кельвина
                        var celsius = Convert.ToDouble(raw, CultureInfo.InvariantCulture) / 10d - 273.15;
                        if (celsius is >= 0 and <= 120) { sum += celsius; count++; }
                    }
                }
            }
            return count > 0 ? Math.Round(sum / count, 1) : null;
        }
        catch (ManagementException e) when (e.ErrorCode is ManagementStatus.NotSupported
                                                        or ManagementStatus.InvalidClass
                                                        or ManagementStatus.InvalidNamespace)
        {
            _thermalUnsupported = true; // датчика нет: больше не опрашиваем
            return null;
        }
        catch
        {
            _wmiScope = null;
            return null;
        }
    }

    private static ManagementScope Connect(string path)
    {
        var scope = new ManagementScope(path);
        scope.Connect();
        return scope;
    }

    private static double? ReadLoad()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        static ulong ToUInt64(FileTime time) => ((ulong)time.High << 32) | time.Low;
        var current = (Idle: ToUInt64(idle), Kernel: ToUInt64(kernel), User: ToUInt64(user));
        lock (TimesLock)
        {
            var previous = _previousTimes;
            _previousTimes = current;
            if (previous is null) return null;
            var idleDelta = current.Idle - previous.Value.Idle;
            var totalDelta = (current.Kernel - previous.Value.Kernel) + (current.User - previous.Value.User);
            return totalDelta == 0 ? null : Math.Clamp(100d * (1d - idleDelta / (double)totalDelta), 0, 100);
        }
    }
}
