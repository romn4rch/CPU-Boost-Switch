using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CPUBoostSwitch;

/// <summary>
/// Чтение и запись параметров процессора в схеме питания: PERFBOOSTMODE, PROCTHROTTLEMAX и SYSCOOLPOL.
/// Основной путь — WinAPI из powrprof.dll: без запуска процессов и мгновенно. powercfg.exe остаётся
/// запасным вариантом для режима Boost на случай, если вызов WinAPI вернёт ошибку.
/// </summary>
internal static class PowerControl
{
    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string BoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
    private const int CommandTimeoutMs = 8000;
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private static readonly Guid SubProcessorGuid = new(SubProcessor);
    private static readonly Guid BoostModeGuid = new(BoostMode);
    private static readonly Guid ThrottleMaxGuid = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid CoolingPolicyGuid = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
    private static int _boostModeUnhidden;
    private static readonly Regex GuidPattern = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);
    private static readonly Regex HexPattern = new(@"0x([0-9a-fA-F]{8})", RegexOptions.Compiled);
    private static readonly Encoding OemEncoding = CreateOemEncoding();

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint value);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint value);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid, IntPtr settingGuid, byte[]? buffer, ref uint bufferSize);

    private static Encoding CreateOemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding((int)GetOEMCP()); }
        catch { return Encoding.GetEncoding(866); }
    }

    public static PowerScheme GetActiveScheme()
    {
        EnsureBoostModeVisible();
        if (TryGetActiveSchemeNative(out var native)) return native;

        var output = Run("powercfg.exe", "/getactivescheme");
        var guid = GuidPattern.Match(output).Value;
        if (guid.Length == 0) throw new InvalidOperationException("Windows не вернула активную схему питания: " + output.Trim());
        var nameMatch = Regex.Match(output, @"\((.*?)\)");
        return new PowerScheme(guid.ToLowerInvariant(), nameMatch.Success ? nameMatch.Groups[1].Value.Trim() : "Схема питания Windows");
    }

    public static (int Ac, int Dc) ReadModes(string scheme)
    {
        if (Guid.TryParse(scheme, out var schemeGuid) && TryReadModesNative(schemeGuid, out var native)) return native;

        var output = Run("powercfg.exe", $"/query {scheme} {SubProcessor} {BoostMode}");
        var values = HexPattern.Matches(output).Select(match => int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        if (values.Length < 2) throw new InvalidOperationException("Не удалось прочитать параметры CPU Boost из схемы питания.");
        return (values[^2], values[^1]);
    }

    public static (int Ac, int Dc) ApplyModes(string scheme, int ac, int dc)
    {
        if (ac is < 0 or > 6 || dc is < 0 or > 6)
            throw new ArgumentOutOfRangeException(nameof(ac), "PERFBOOSTMODE должен быть от 0 до 6.");
        var previous = ReadModes(scheme);
        try
        {
            WriteModes(scheme, ac, dc);
            var actual = ReadModes(scheme);
            if (actual != (ac, dc)) throw new InvalidOperationException($"Повторная проверка получила AC {actual.Ac} и DC {actual.Dc} вместо {ac} и {dc}.");
            return actual;
        }
        catch (Exception error)
        {
            try
            {
                WriteModes(scheme, previous.Ac, previous.Dc);
                if (ReadModes(scheme) != previous) throw new InvalidOperationException("Windows не подтвердила возврат предыдущих значений.");
            }
            catch (Exception rollback)
            {
                throw new InvalidOperationException(error.Message + "\nНе удалось вернуть предыдущие значения: " + rollback.Message, error);
            }
            throw;
        }
    }

    /// <summary>Максимальное состояние процессора и политика охлаждения схемы. Недоступные значения — null.</summary>
    public static PowerExtras ReadExtras(string scheme)
    {
        if (!Guid.TryParse(scheme, out var schemeGuid)) return PowerExtras.None;
        return new PowerExtras(
            ReadIndex(schemeGuid, ThrottleMaxGuid, true),
            ReadIndex(schemeGuid, ThrottleMaxGuid, false),
            ReadIndex(schemeGuid, CoolingPolicyGuid, true),
            ReadIndex(schemeGuid, CoolingPolicyGuid, false));
    }

    /// <summary>
    /// Записывает заданные (не null) значения и сразу применяет схему.
    /// Возвращает текст предупреждения, если Windows не приняла часть параметров, иначе null.
    /// </summary>
    public static string? WriteExtras(string scheme, PowerExtras extras)
    {
        if (extras.IsEmpty) return null;
        if (!Guid.TryParse(scheme, out var schemeGuid)) return "Не удалось определить схему питания для дополнительных параметров.";

        var failed = new List<string>();
        if (!TryWriteIndex(schemeGuid, ThrottleMaxGuid, true, extras.ThrottleAc)) failed.Add("макс. состояние процессора (сеть)");
        if (!TryWriteIndex(schemeGuid, ThrottleMaxGuid, false, extras.ThrottleDc)) failed.Add("макс. состояние процессора (батарея)");
        if (!TryWriteIndex(schemeGuid, CoolingPolicyGuid, true, extras.CoolingAc)) failed.Add("политика охлаждения (сеть)");
        if (!TryWriteIndex(schemeGuid, CoolingPolicyGuid, false, extras.CoolingDc)) failed.Add("политика охлаждения (батарея)");

        var activeGuid = schemeGuid;
        try { PowerSetActiveScheme(IntPtr.Zero, ref activeGuid); } catch { }

        return failed.Count == 0
            ? null
            : "Windows не приняла параметры: " + string.Join(", ", failed) + ". Возможно, на этом устройстве они не поддерживаются.";
    }

    public static string OpenPowerSettingsUri => "ms-settings:powersleep";

    private static void WriteModes(string scheme, int ac, int dc)
    {
        EnsureBoostModeVisible();
        if (Guid.TryParse(scheme, out var schemeGuid) && TryWriteModesNative(schemeGuid, ac, dc)) return;

        Run("powercfg.exe", $"/setacvalueindex {scheme} {SubProcessor} {BoostMode} {ac}");
        Run("powercfg.exe", $"/setdcvalueindex {scheme} {SubProcessor} {BoostMode} {dc}");
        Run("powercfg.exe", $"/setactive {scheme}");
    }

    private static void EnsureBoostModeVisible()
    {
        if (Volatile.Read(ref _boostModeUnhidden) != 0) return;
        try
        {
            Run("powercfg.exe", $"/attributes {SubProcessor} {BoostMode} -ATTRIB_HIDE");
            Volatile.Write(ref _boostModeUnhidden, 1);
        }
        catch { }
    }

    private static int? ReadIndex(Guid schemeGuid, Guid setting, bool ac)
    {
        try
        {
            var subGroup = SubProcessorGuid;
            var settingGuid = setting;
            uint value;
            var result = ac
                ? PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref settingGuid, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref settingGuid, out value);
            if (result != ErrorSuccess) return null;
            return (int)value;
        }
        catch { return null; }
    }

    private static bool TryWriteIndex(Guid schemeGuid, Guid setting, bool ac, int? value)
    {
        if (value is not { } number) return true;
        try
        {
            var subGroup = SubProcessorGuid;
            var settingGuid = setting;
            var result = ac
                ? PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref settingGuid, (uint)number)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref settingGuid, (uint)number);
            return result == ErrorSuccess;
        }
        catch { return false; }
    }

    private static bool TryGetActiveSchemeNative(out PowerScheme scheme)
    {
        scheme = null!;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != ErrorSuccess || pointer == IntPtr.Zero) return false;
            Guid guid;
            try { guid = Marshal.PtrToStructure<Guid>(pointer); }
            finally { LocalFree(pointer); }
            scheme = new PowerScheme(guid.ToString("D"), ReadFriendlyName(guid) ?? "Схема питания Windows");
            return true;
        }
        catch { return false; }
    }

    private static string? ReadFriendlyName(Guid schemeGuid)
    {
        try
        {
            uint size = 0;
            var result = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if ((result != ErrorSuccess && result != ErrorMoreData) || size == 0 || size > 4096) return null;
            var buffer = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != ErrorSuccess) return null;
            var name = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(size, (uint)buffer.Length)).TrimEnd('\0').Trim();
            return name.Length == 0 ? null : name;
        }
        catch { return null; }
    }

    private static bool TryReadModesNative(Guid schemeGuid, out (int Ac, int Dc) modes)
    {
        modes = default;
        var ac = ReadIndex(schemeGuid, BoostModeGuid, true);
        var dc = ReadIndex(schemeGuid, BoostModeGuid, false);
        if (ac is null || dc is null) return false;
        modes = (ac.Value, dc.Value);
        return true;
    }

    private static bool TryWriteModesNative(Guid schemeGuid, int ac, int dc)
    {
        try
        {
            if (!TryWriteIndex(schemeGuid, BoostModeGuid, true, ac)) return false;
            if (!TryWriteIndex(schemeGuid, BoostModeGuid, false, dc)) return false;
            // Повторная активация схемы применяет новые значения сразу.
            return PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid) == ErrorSuccess;
        }
        catch { return false; }
    }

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
    private static (double? FrequencyMhz, double? TemperatureC, double? PackagePowerW, double? TjMaxC) _lastWmi;

    /// <summary>Использовать точные датчики (LibreHardwareMonitor + PawnIO), если они доступны.</summary>
    public static volatile bool PreferPreciseSensors = true;
    public static volatile bool CollectPackagePower;

    /// <summary>Откуда взята последняя температура: «CPU Package», «ACPI» и т. п.</summary>
    public static string? LastTemperatureSource { get; private set; }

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
        var readings = await Task.Run(ReadWmi).ConfigureAwait(false);
        return new CpuTelemetry(load, readings.FrequencyMhz, readings.TemperatureC, onAc, LastTemperatureSource,
            readings.PackagePowerW, readings.TjMaxC);
    }

    /// <summary>Источник питания без WMI и без внешних процессов.</summary>
    public static bool? ReadOnAc()
    {
        if (!GetSystemPowerStatus(out var power)) return null;
        return power.AcLineStatus switch { 0 => false, 1 => true, _ => null };
    }

    public static (double? FrequencyMhz, double? TemperatureC, double? PackagePowerW, double? TjMaxC) ReadWmi()
    {
        // Если предыдущий опрос ещё идёт (тики по 500 мс), не ставим запросы в очередь,
        // а возвращаем последние известные значения.
        if (!Monitor.TryEnter(WmiLock)) return _lastWmi;
        try
        {
            var sensors = ReadTemperature(CollectPackagePower);
            _lastWmi = (ReadFrequency(), sensors.TemperatureC, sensors.PackagePowerW, sensors.TjMaxC);
            return _lastWmi;
        }
        finally { Monitor.Exit(WmiLock); }
    }

    private static CpuSensorReadings ReadTemperature(bool collectPackagePower)
    {
        var sensors = PreferPreciseSensors || collectPackagePower
            ? SensorService.ReadCpuReadings(collectPackagePower)
            : default;
        if (PreferPreciseSensors && sensors.TemperatureC is not null)
        {
            LastTemperatureSource = sensors.TemperatureSensor;
            return sensors;
        }
        var acpi = ReadAcpiTemperature();
        LastTemperatureSource = acpi is null ? null : "ACPI";
        return sensors with { TemperatureC = acpi, TemperatureSensor = acpi is null ? null : "ACPI" };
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

    private static double? ReadAcpiTemperature()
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
