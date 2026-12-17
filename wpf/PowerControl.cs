using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CPUBoostSwitch;

internal static class PowerControl
{
    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string BoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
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
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(8000))
        {
            process.Kill(true);
            throw new TimeoutException($"Команда {executable} выполнялась слишком долго.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
        return stdout;
    }
}

internal sealed class TelemetryService
{
    private const uint SnapshotProcesses = 0x00000002;
    private static readonly object TimesLock = new();
    private static (ulong Idle, ulong Kernel, ulong User)? _previousTimes;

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
        var onAc = GetSystemPowerStatus(out var power) ? power.AcLineStatus switch { 0 => false, 1 => true, _ => (bool?)null } : null;
        var (frequency, temperature) = await Task.Run(ReadWmi).ConfigureAwait(false);
        return new CpuTelemetry(load, frequency, temperature, onAc);
    }

    public static (double? FrequencyMhz, double? TemperatureC) ReadWmi()
    {
        const string script = @"
$ErrorActionPreference = 'SilentlyContinue'
$cpu = @(Get-CimInstance -ClassName Win32_Processor)
$mhz = $null
if ($cpu.Count -gt 0) { $n = ($cpu | Measure-Object -Property CurrentClockSpeed -Average).Average; if ($n -gt 0) { $mhz = [Math]::Round($n, 0) } }
$temp = $null
$z = @(Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature)
$v = @($z | ForEach-Object { [double]$_.CurrentTemperature / 10 - 273.15 } | Where-Object { $_ -ge 0 -and $_ -le 120 })
if ($v.Count -gt 0) { $temp = [Math]::Round(($v | Measure-Object -Average).Average, 1) }
[PSCustomObject]@{MHz=$mhz;TempC=$temp} | ConvertTo-Json -Compress
";
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -Command \"" + script + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                }
            };
            process.Start();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(7000)) { process.Kill(true); return (null, null); }
            var line = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (string.IsNullOrWhiteSpace(line)) return (null, null);
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            double? mhz = ReadNumber(root, "MHz");
            double? temp = ReadNumber(root, "TempC");
            return (mhz, temp);
        }
        catch { return (null, null); }
    }

    private static double? ReadNumber(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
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
