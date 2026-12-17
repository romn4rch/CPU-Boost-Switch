using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CPUBoostSwitch;

/// <summary>
/// Определяет полноэкранное приложение на переднем плане (игры в эксклюзивном режиме
/// и в окне без рамки). Браузеры, плееры и другие процессы из списка исключений пропускаются,
/// чтобы видео на весь экран не включало «Максимум». Вызов дешёвый: два WinAPI и один процесс.
/// </summary>
internal static class FullscreenWatcher
{
    private const int QunsBusy = 2;
    private const int QunsRunningD3DFullScreen = 3;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>Имя процесса полноэкранного приложения или null, если его нет или оно в исключениях.</summary>
    public static string? DetectFullscreenApp(IReadOnlyCollection<string> exclusions)
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) != 0) return null;
            if (state is not (QunsBusy or QunsRunningD3DFullScreen)) return null;

            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return null;
            GetWindowThreadProcessId(window, out var processId);
            if (processId == 0 || processId == (uint)Environment.ProcessId) return null;

            using var process = Process.GetProcessById((int)processId);
            var name = process.ProcessName;
            foreach (var excluded in exclusions)
                if (string.Equals(NormalizeName(excluded), name, StringComparison.OrdinalIgnoreCase)) return null;
            return name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>« C:\Games\Game.EXE » → «Game»: имя процесса без пути и расширения.</summary>
    public static string NormalizeName(string value)
    {
        var name = Path.GetFileName(value.Trim().Trim('"')).Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
