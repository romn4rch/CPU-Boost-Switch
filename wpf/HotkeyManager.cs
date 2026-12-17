using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace CPUBoostSwitch;

/// <summary>Сочетание клавиш вида «Ctrl+Alt+B»: разбор, форматирование и коды для RegisterHotKey.</summary>
internal readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    public uint Win32Modifiers =>
        (Modifiers.HasFlag(ModifierKeys.Alt) ? ModAlt : 0)
        | (Modifiers.HasFlag(ModifierKeys.Control) ? ModControl : 0)
        | (Modifiers.HasFlag(ModifierKeys.Shift) ? ModShift : 0)
        | (Modifiers.HasFlag(ModifierKeys.Windows) ? ModWin : 0);

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    /// <summary>Сочетание пригодно для глобальной горячей клавиши: есть Ctrl, Alt или Win и обычная клавиша.</summary>
    public bool IsUsable =>
        (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0
        && Key != Key.None && !IsModifierKey(Key);

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static string ModifiersText(ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 2) return false;

        var modifiers = ModifierKeys.None;
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win": case "windows": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        }
        if (!TryParseKey(tokens[^1], out var key)) return false;
        gesture = new HotkeyGesture(modifiers, key);
        return gesture.IsUsable;
    }

    public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    private static string KeyName(Key key)
    {
        if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (int)(key - Key.NumPad0);
        return key.ToString();
    }

    private static bool TryParseKey(string token, out Key key)
    {
        key = Key.None;
        if (token.Length == 1 && char.IsDigit(token[0]))
        {
            key = Key.D0 + (token[0] - '0');
            return true;
        }
        if (token.Length == 4 && token.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && char.IsDigit(token[3]))
        {
            key = Key.NumPad0 + (token[3] - '0');
            return true;
        }
        return Enum.TryParse(token, true, out key) && Enum.IsDefined(key) && key != Key.None && !IsModifierKey(key);
    }
}

/// <summary>
/// Глобальные горячие клавиши через RegisterHotKey. Работают, даже когда окно скрыто в трей
/// (дескриптор окна WPF сохраняется после Hide()).
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const int ErrorHotkeyAlreadyRegistered = 1409;
    private const int TestId = 0xBFFF;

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

    /// <summary>Регистрирует сочетание. Возвращает текст ошибки или null при успехе.</summary>
    public string? Register(int id, HotkeyGesture gesture, Action action)
    {
        if (RegisterHotKey(_handle, id, gesture.Win32Modifiers | ModNoRepeat, gesture.VirtualKey))
        {
            _actions[id] = action;
            return null;
        }
        return Describe(gesture, Marshal.GetLastWin32Error());
    }

    /// <summary>Проверяет, свободно ли сочетание, не оставляя его зарегистрированным.</summary>
    public string? Test(HotkeyGesture gesture)
    {
        if (!RegisterHotKey(_handle, TestId, gesture.Win32Modifiers | ModNoRepeat, gesture.VirtualKey))
            return Describe(gesture, Marshal.GetLastWin32Error());
        UnregisterHotKey(_handle, TestId);
        return null;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys.ToArray()) UnregisterHotKey(_handle, id);
        _actions.Clear();
    }

    private static string Describe(HotkeyGesture gesture, int code) => code == ErrorHotkeyAlreadyRegistered
        ? Loc.T("{0} is already used by another program (code {1})", gesture, code)
        : Loc.T("{0} could not be registered (code {1})", gesture, code);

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
