using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CPUBoostSwitch;

/// <summary>
/// Короткое полупрозрачное уведомление (OSD) в выбранном углу экрана. Не забирает фокус,
/// не перехватывает мышь и не появляется на панели задач, поэтому не мешает игре.
/// В играх в эксклюзивном полноэкранном режиме Windows может его не показать.
/// </summary>
internal sealed class OsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;
    private const double ScreenMargin = 24;

    private readonly TextBlock _title;
    private readonly TextBlock _text;
    private readonly Border _accent;
    private readonly DispatcherTimer _timer;
    private bool _hidePending;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    public OsdWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 320;
        SizeToContent = SizeToContent.Height;
        Opacity = 0;

        _title = new TextBlock
        {
            FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), TextWrapping = TextWrapping.Wrap,
        };
        _text = new TextBlock
        {
            FontSize = 13, Margin = new Thickness(0, 4, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDC)),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), TextWrapping = TextWrapping.Wrap,
        };
        _accent = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 12, 0) };

        var texts = new StackPanel();
        texts.Children.Add(_title);
        texts.Children.Add(_text);
        var row = new DockPanel();
        DockPanel.SetDock(_accent, Dock.Left);
        row.Children.Add(_accent);
        row.Children.Add(texts);

        Content = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1D, 0x22, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x39, 0x43, 0x52)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 18, 12),
            Child = row,
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => FadeOut();
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    /// <param name="corner">top-left, top-right, bottom-left или bottom-right.</param>
    /// <param name="seconds">Сколько секунд уведомление видно до начала затухания.</param>
    public void ShowMessage(string title, string text, Color accent, string corner = "bottom-right", double seconds = 1.5)
    {
        _title.Text = title;
        _text.Text = text;
        _text.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        _accent.Background = new SolidColorBrush(accent);
        _hidePending = false;

        if (!IsVisible) Show();
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        Left = corner.EndsWith("left", StringComparison.Ordinal) ? area.Left + ScreenMargin : area.Right - ActualWidth - ScreenMargin;
        Top = corner.StartsWith("top", StringComparison.Ordinal) ? area.Top + ScreenMargin : area.Bottom - ActualHeight - ScreenMargin;

        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.5, 5));
        _timer.Start();
    }

    private void FadeOut()
    {
        _timer.Stop();
        _hidePending = true;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
        fade.Completed += (_, _) => { if (_hidePending) Hide(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private void MakeClickThrough()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExTransparent | WsExToolWindow | WsExNoActivate));
    }
}
