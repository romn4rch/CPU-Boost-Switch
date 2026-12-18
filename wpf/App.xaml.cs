using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace CPUBoostSwitch;

public partial class App : Application
{
    internal const string MutexName = "CPUBoostSwitch_SingleInstance";
    private const string ShowEventName = "CPUBoostSwitch_ShowWindow";
    internal const string CommandPipeName = "CPUBoostSwitch_Commands";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private CancellationTokenSource? _commandPipeCancellation;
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

        if (!CommandLineCommand.TryParse(e.Args, out var command))
        {
            Environment.ExitCode = 1;
            Shutdown(1);
            return;
        }

        // Только один экземпляр: второй запуск просит первый показать окно и завершается.
        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            if (command.HasCommand)
            {
                var result = ForwardCommand(e.Args);
                Environment.ExitCode = result;
                _instanceMutex.Dispose();
                _instanceMutex = null;
                Shutdown(result);
                return;
            }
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
        var window = new CPUBoostSwitch.MainWindow(e.Args);
        if (window.StartsHidden)
        {
            // Запуск при входе в Windows: окно не мигает на экране и на панели задач.
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Minimized;
        }
        MainWindow = window;
        _commandPipeCancellation = new CancellationTokenSource();
        _ = RunCommandPipeAsync(window, _commandPipeCancellation.Token);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        _commandPipeCancellation?.Cancel();
        _commandPipeCancellation?.Dispose();
        SensorService.Close();
        Loc.WriteMissing();
        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
        }
        base.OnExit(e);
    }

    private static int ForwardCommand(string[] arguments)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", CommandPipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            client.ReadTimeout = 5000;
            client.WriteTimeout = 5000;
            using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, true);
            using var writer = new StreamWriter(client, Encoding.UTF8, 1024, true) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(arguments));
            return int.TryParse(reader.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : 2;
        }
        catch { return 2; }
    }

    private async Task RunCommandPipeAsync(CPUBoostSwitch.MainWindow window, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    CommandPipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken);
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, true);
                using var writer = new StreamWriter(server, Encoding.UTF8, 1024, true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(cancellationToken);
                var args = line is null ? null : JsonSerializer.Deserialize<string[]>(line);
                var result = args is null ? 2 : await Dispatcher.InvokeAsync(() => window.ExecuteCommandAsync(args)).Task.Unwrap();
                await writer.WriteLineAsync(result.ToString(CultureInfo.InvariantCulture));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                WriteCrashLog("Command pipe", error);
                try { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            }
        }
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
