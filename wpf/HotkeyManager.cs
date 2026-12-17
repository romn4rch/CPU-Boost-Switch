using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CPUBoostSwitch;

/// <summary>
/// Глобальные горячие клавиши через RegisterHotKey. Работают, даже когда окно скрыто в трей
/// (дескриптор окна WPF сохраняется после Hide()).
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private readonly IntPtr _handle;
    private readonly HwndSource? _source;
    private readonly Dictionary<int, Action> _actions = new();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    public HotkeyManager(Window window)
    {
        _handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WndProc);
    }

    /// <summary>Регистрирует Ctrl+Alt+клавиша. Возвращает текст ошибки или null при успехе.</summary>
    public string? RegisterCtrlAlt(int id, uint virtualKey, string label, Action action)
    {
        if (RegisterHotKey(_handle, id, ModControl | ModAlt | ModNoRepeat, virtualKey))
        {
            _actions[id] = action;
            return null;
        }
        var code = Marshal.GetLastWin32Error();
        return code == ErrorHotkeyAlreadyRegistered
            ? $"{label} уже занята другой программой (код {code})"
            : $"{label} не зарегистрирована (код {code})";
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys.ToArray()) UnregisterHotKey(_handle, id);
        _actions.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            action();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
    }
}
