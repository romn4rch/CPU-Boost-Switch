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
            using var client = new NamedPipeClientStream(".", CommandPipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(command.ToWire());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var reply = ReadMessageAsync(client, timeout.Token).GetAwaiter().GetResult();
            return int.TryParse(reply, NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : CliCommand.ExitFailed;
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
        _ = Task.Run(() => CommandServerLoopAsync(server, command =>
            Dispatcher.InvokeAsync(() =>
                (MainWindow as CPUBoostSwitch.MainWindow)?.ExecuteCommandAsync(command)
                ?? Task.FromResult(CliCommand.ExitFailed)).Task.Unwrap(), token));
    }

    internal const int MaxMessageBytes = 256;
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // The limit excludes LF or CRLF. Never dispatch a prefix, even on EOF.
    internal static async Task<string?> ReadMessageAsync(Stream input, CancellationToken token)
    {
        var bytes = new byte[MaxMessageBytes + 2];
        var used = 0;
        while (used < bytes.Length)
        {
            var count = await input.ReadAsync(bytes.AsMemory(used), token).ConfigureAwait(false);
            if (count == 0) return null;
            var end = Array.IndexOf(bytes, (byte)'\n', used, count);
            if (end >= 0)
            {
                if (end > 0 && bytes[end - 1] == '\r') end--;
                if (end > MaxMessageBytes || Array.IndexOf(bytes, (byte)'\r', 0, end) >= 0) return null;
                try { return StrictUtf8.GetString(bytes, 0, end); }
                catch (DecoderFallbackException) { return null; }
            }
            used += count;
            if (used > MaxMessageBytes && bytes[MaxMessageBytes] != '\r') return null;
        }
        return null;
    }

    internal static Task CommandServerLoopAsync(string name, Func<CliCommand, Task<int>> execute, CancellationToken token)
        => CommandServerLoopAsync(InstanceObjects.Pipe(name), execute, token);

    private static async Task CommandServerLoopAsync(NamedPipeServerStream server, Func<CliCommand, Task<int>> execute, CancellationToken token)
    {
        await using var lifetime = server;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await server.WaitForConnectionAsync(token);
                try
                {
                    string? line;
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        deadline.CancelAfter(ReadTimeout);
                        line = await ReadMessageAsync(server, deadline.Token);
                        deadline.Token.ThrowIfCancellationRequested();
                    }
                    var code = line != null && CliCommand.FromWire(line) is { } command
                        ? await execute(command) : CliCommand.ExitInvalid;
                    await InstanceObjects.ReplyAsync(server, code, token);
                }
                catch (IOException) { /* the client disconnected */ }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { /* expired connection only */ }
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
        var logged = WriteCrashLog("UI", e.Exception);
        e.Handled = true;
        if (_errorDialogShown) return;
        _errorDialogShown = true;
        MessageBox.Show(
            logged ? Loc.F("Произошла непредвиденная ошибка. Приложение продолжит работу.\n\n{0}\n\nПодробности записаны в файл:\n{1}",
                Loc.Msg(e.Exception.Message), CrashLogPath) : Loc.Msg(e.Exception.Message),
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

    internal static bool WriteCrashLog(string source, Exception error)
    {
        try
        {
            var text = new StringBuilder()
                .AppendLine($"[{DateTime.Now:dd.MM.yyyy HH:mm:ss}] {source}")
                .AppendLine(error.ToString())
                .AppendLine()
                .ToString();
            return CrashLog.TryWrite(CrashLogPath, text);
        }
        catch { return false; }
    }
}
