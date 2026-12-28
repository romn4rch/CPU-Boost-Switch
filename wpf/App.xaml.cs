using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace CPUBoostSwitch;

public partial class App : Application
{
    internal const string MutexName = "CPUBoostSwitch_SingleInstance";
    private const string ShowEventName = "CPUBoostSwitch_ShowWindow";
    private const string CommandPipeName = "CPUBoostSwitch_Command";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private CancellationTokenSource? _pipeCts;
    private bool _errorDialogShown;

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [UpdateStage.Switch])
        {
            try { UpdateStage.RunWorker(); }
            catch (Exception error)
            {
                Environment.ExitCode = 1;
                MessageBox.Show(error.Message, "CPU Boost Switch — Update failed",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }
        // Приложение запускается без App.xaml: окно создаётся в OnStartup
        // только для первого экземпляра.
        var app = new App();
        app.Run();
    }

    private static string CrashLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CPUBoostSwitch", "crash.log");

    /// <summary>Запуск сразу в трей: вход в Windows, --tray/--minimized или команда командной строки.</summary>
    internal static bool IsSilentStart(IEnumerable<string> args)
    {
        var list = args.ToList();
        return CliCommand.HasCommand(list) || list.Any(arg =>
            arg.Equals("--startup", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--tray", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Неверная команда (например, --boost 9) ничего не меняет и не запускает приложение.
        var command = CliCommand.Parse(e.Args, out var cliError);
        if (cliError is not null)
        {
            WriteCrashLog("CLI", new ArgumentException(cliError));
            Shutdown(CliCommand.ExitInvalid);
            return;
        }

        // Только один экземпляр: второй запуск передаёт команду первому или просит показать окно.
        try
        {
            _instanceMutex = InstanceObjects.Acquire(MutexName, out var first);
            if (!first)
            {
                _instanceMutex.Dispose();
                _instanceMutex = null;
                using var existing = InstanceObjects.ShowEvent(ShowEventName, false);
                if (command != null) Shutdown(SendToRunningInstance(command));
                else
                {
                    if (!IsSilentStart(e.Args)) existing.Set();
                    Shutdown(CliCommand.ExitOk);
                }
                return;
            }

            _showEvent = InstanceObjects.ShowEvent(ShowEventName, true);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) =>
                Dispatcher.BeginInvoke(new Action(() => (MainWindow as CPUBoostSwitch.MainWindow)?.ShowFromAnotherInstance())),
                null, Timeout.Infinite, false);
            StartCommandServer();
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or
            WaitHandleCannotBeOpenedException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            WriteCrashLog("Startup IPC", error);
            if (command == null)
                MessageBox.Show(Loc.T("Конфликт объектов запуска. Закройте другие экземпляры приложения и повторите попытку."),
                    "CPU Boost Switch", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(CliCommand.ExitFailed);
            return;
        }

        base.OnStartup(e);
        // Окно OSD тоже считается окном приложения, поэтому выходим по закрытию главного окна.
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var window = new CPUBoostSwitch.MainWindow();
        // Выпадающие списки и поля ввода в цветах темы (иначе в тёмной теме они белые).
        if (ThemedControls.Create() is { } themed) window.Resources.MergedDictionaries.Add(themed);
        if (window.StartsHidden)
        {
            // Запуск при входе в Windows или по команде: окно не мигает на экране и на панели задач.
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Minimized;
        }
        MainWindow = window;
        window.ContentRendered += (_, _) => UpdateStage.ConfirmStartup();
        window.Show();

        // Приложение не было запущено: стартуем в трее и выполняем команду после загрузки.
        if (command is not null) _ = window.ExecuteCommandAsync(command);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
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

    // ---------- Команды от других запусков (именованный канал) ----------

    /// <summary>Отправляет команду запущенному экземпляру и ждёт код результата.</summary>
    private static int SendToRunningInstance(CliCommand command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", CommandPipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            // Первый экземпляр мог только что стартовать: Connect сам повторяет попытки до тайм-аута.
            client.Connect(5000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);
            writer.WriteLine(command.ToWire());
            var reply = reader.ReadLineAsync();
            if (!reply.Wait(TimeSpan.FromSeconds(30))) return CliCommand.ExitFailed;
            return int.TryParse(reply.Result, NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : CliCommand.ExitFailed;
        }
        catch (Exception error)
        {
            WriteCrashLog("CLI", error);
            return CliCommand.ExitFailed;
        }
    }

    private void StartCommandServer()
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;
        var server = InstanceObjects.Pipe(CommandPipeName);
        _ = Task.Run(() => CommandServerLoopAsync(server, token));
    }

    private async Task CommandServerLoopAsync(NamedPipeServerStream server, CancellationToken token)
    {
        await using var lifetime = server;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await server.WaitForConnectionAsync(token);
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);

                var line = await reader.ReadLineAsync(token);
                var code = CliCommand.ExitInvalid;
                if (line is not null && CliCommand.FromWire(line) is { } command)
                {
                    var operation = Dispatcher.InvokeAsync(() =>
                        (MainWindow as CPUBoostSwitch.MainWindow)?.ExecuteCommandAsync(command)
                        ?? Task.FromResult(CliCommand.ExitFailed));
                    code = await await operation.Task;
                }
                await InstanceObjects.ReplyAsync(server, code, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception error)
            {
                WriteCrashLog("CLI pipe", error);
                try { await Task.Delay(1000, token); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                try { server.Disconnect(); }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
        }
    }

    // ---------- Ошибки ----------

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
