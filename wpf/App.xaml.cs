using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace CPUBoostSwitch;

public partial class App : Application
{
    internal const string MutexName = "CPUBoostSwitch_SingleInstance";
    private const string ShowEventName = "CPUBoostSwitch_ShowWindow";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private bool _errorDialogShown;

    [STAThread]
    public static void Main()
    {
        // Приложение запускается без App.xaml: окно создаётся в OnStartup
        // только для первого экземпляра.
        var app = new App();
        app.Run();
    }

    private static string CrashLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CPUBoostSwitch", "crash.log");

    internal static bool IsSilentStart(IEnumerable<string> args) => args.Any(arg =>
        arg.Equals("--startup", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--tray", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Только один экземпляр: второй запуск просит первый показать окно и завершается.
        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            if (!IsSilentStart(e.Args))
            {
                try
                {
                    using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                    existing.Set();
                }
                catch { /* первый экземпляр ещё не успел создать событие */ }
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) =>
            Dispatcher.BeginInvoke(new Action(() => (MainWindow as CPUBoostSwitch.MainWindow)?.ShowFromAnotherInstance())),
            null, Timeout.Infinite, false);

        base.OnStartup(e);
        // Окно OSD тоже считается окном приложения, поэтому выходим по закрытию главного окна.
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var window = new CPUBoostSwitch.MainWindow();
        if (window.StartsHidden)
        {
            // Запуск при входе в Windows: окно не мигает на экране и на панели задач.
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Minimized;
        }
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        SensorService.Close();
        Loc.WriteMissing();
        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("UI", e.Exception);
        e.Handled = true;
        if (_errorDialogShown) return;
        _errorDialogShown = true;
        MessageBox.Show(
            Loc.F("Произошла непредвиденная ошибка. Приложение продолжит работу.\n\n{0}\n\nПодробности записаны в файл:\n{1}",
                Loc.Msg(e.Exception.Message), CrashLogPath),
            "CPU Boost Switch", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error) WriteCrashLog("AppDomain", error);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("Task", e.Exception);
        e.SetObserved();
    }

    internal static void WriteCrashLog(string source, Exception error)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            var info = new FileInfo(CrashLogPath);
            if (info.Exists && info.Length > 1_000_000) info.Delete();
            var text = new StringBuilder()
                .AppendLine($"[{DateTime.Now:dd.MM.yyyy HH:mm:ss}] {source}")
                .AppendLine(error.ToString())
                .AppendLine()
                .ToString();
            File.AppendAllText(CrashLogPath, text, Encoding.UTF8);
        }
        catch { /* журнал ошибок не должен сам ронять приложение */ }
    }
}
