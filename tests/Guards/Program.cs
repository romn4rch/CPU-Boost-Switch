using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using CPUBoostSwitch;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}
static void Reject(Action action)
{
    try { action(); }
    catch (Exception e) when (e is InvalidDataException or JsonException or UnauthorizedAccessException or
        IOException or WaitHandleCannotBeOpenedException) { return; }
    throw new Exception("Expected rejection");
}

var name = "CBS.Guards." + Guid.NewGuid().ToString("N");
using (var mutex = InstanceObjects.Acquire(name, out var first))
{
    using var second = InstanceObjects.Acquire(name, out var duplicate);
    Check(first && !duplicate, "single instance");
    Reject(() => InstanceObjects.ShowEvent(name, true).Dispose());
    Reject(() => InstanceObjects.ShowEvent(name + ".missing", false).Dispose());
    using var show = InstanceObjects.ShowEvent(name + ".show", true);
    using var other = InstanceObjects.ShowEvent(name + ".show", false);
    other.Set();
    Check(show.WaitOne(100), "second instance signal");
    Reject(() => InstanceObjects.ShowEvent(name + ".show", true).Dispose());
    mutex.ReleaseMutex();
}
using (var pipe = InstanceObjects.Pipe(name))
{
    Reject(() => InstanceObjects.Pipe(name).Dispose());
    for (var i = 0; i < 2; i++)
    {
        var wait = pipe.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        var reply = InstanceObjects.ReplyAsync(pipe, i, CancellationToken.None);
        using var reader = new StreamReader(client);
        Check(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)) == i.ToString(), "reply lost");
        client.Dispose();
        await reply.WaitAsync(TimeSpan.FromSeconds(2));
        pipe.Disconnect();
    }
}
Console.WriteLine("PASS 09 instance ACL, collisions, signal and pipe reuse");

var root = args.Single();
var import = Path.Combine(root, "import.json");
var store = new SettingsStore();
File.WriteAllText(import, "{\"last_preset\":\"eco\"}");
Check(store.ReadImport(import).LastPreset == "eco", "normal import");
File.WriteAllText(import, new string('x', InputLimits.MaxBytes + 1));
Reject(() => store.ReadImport(import));
Reject(() => InputLimits.Read(import));
File.WriteAllText(import, "{\"auto_power\":true,\"nested\":" + new string('[', 33) + new string(']', 33) + "}");
Reject(() => store.ReadImport(import));
File.WriteAllText(import, JsonSerializer.Serialize(new { auto_power = true, game_paths = new string[2049] }));
Reject(() => store.ReadImport(import));
Console.WriteLine("PASS 11 normal import, byte, depth and collection limits");

var games = Path.Combine(root, "games");
var game = Path.Combine(games, "game.exe");
File.WriteAllText(game, "fixture");
File.WriteAllText(Path.Combine(root, "outside", "game.exe"), "fixture");
Check(GameScanner.ResolveChild(games, "game.exe") == game, "local game");
foreach (var child in new[] { "../outside/game.exe", @"redirect\game.exe", game, @"\\example\share", "game.exe:ads" })
    Check(GameScanner.ResolveChild(games, child) == null, "unsafe path " + child);
Check(GameScanner.FindExecutables(games).Files.SequenceEqual([game]), "recursive scan escaped root");
Console.WriteLine("PASS 12 local, traversal, absolute, UNC, ADS and junction");

var version = new Version(99, 0, 0);
var url = "https://github.com/romn4rch/CPU-Boost-Switch/releases";
var names = new[] { ReleaseManifest.Asset(version, true), ReleaseManifest.Asset(version, false),
    "SHA256SUMS.txt", "SHA256SUMS.txt.sig" };
string Release(IEnumerable<string> files) => JsonSerializer.Serialize(new {
    tag_name = "v99.0.0", html_url = url + "/tag/v99.0.0",
    assets = files.Select(n => new { name = n, browser_download_url = url + "/download/v99.0.0/" + n })
});
Check(UpdateService.ParseRelease(Release(names))?.Version == version, "release");
foreach (var json in new[] { "[]", "{", "{}", "{\"tag_name\":1}", Release(names.Skip(1)),
    Release(names.Append(names[0])), Release(names).Replace("https:", "http:"),
    Release(names).Replace("/download/", "/wrong/"),
    Release(names).Replace("github.com", "github.com.example") })
    Reject(() => UpdateService.ParseRelease(json));
Console.WriteLine("PASS 15 release schema, URLs, missing and duplicate assets");

var queue = new CommandQueue();
var timeout = TimeSpan.FromSeconds(3);
int calls = 0;
Task<int> Command() { calls++; return Task.FromResult(CliCommand.ExitOk); }
Check(await queue.ExecuteAsync(Command, TimeSpan.FromMilliseconds(40)) == 2 && calls == 0, "expired queue");
var block = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var pending = queue.ExecuteAsync(() => { started.SetResult(); return block.Task; }, timeout);
queue.SetAvailable(true);
await started.Task.WaitAsync(timeout);
var next = queue.ExecuteAsync(Command, timeout);
Check(!next.IsCompleted, "concurrent command");
block.SetResult(CliCommand.ExitInvalid);
Check(await pending == 1 && await next == 0 && calls == 1, "command results");
queue.SetAvailable(false);
var stopped = queue.ExecuteAsync(Command, timeout);
queue.Stop();
Check(await stopped == 2 && calls == 1, "shutdown");
Console.WriteLine("PASS 16 readiness, serialization, exit codes, timeout and shutdown");

var installs = 0;
Task<PawnIoInstallResult> Install() { installs++; return Task.FromResult(PawnIoInstallResult.Installed); }
Check(SensorService.ConfirmInstallation(false, Install) == null && installs == 0, "declined");
Check(await SensorService.ConfirmInstallation(true, Install)! == PawnIoInstallResult.Installed && installs == 1, "confirmed");
Console.WriteLine("PASS 17 no install before consent");
