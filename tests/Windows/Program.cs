using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using CPUBoostSwitch;

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

static void Throws<T>(Action execute) where T : Exception
{
    try { execute(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

using var identity = WindowsIdentity.GetCurrent();
var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
var role = elevated ? "Administrator" : "Standard";
Console.WriteLine($"Windows token: {role}");
Check(args.Length == 2 && (args[1] == "Auto" || args[1] == role), $"Unexpected test arguments: {string.Join(", ", args)}");
var root = args[0];
var cwd = Environment.CurrentDirectory;
try
{
    Environment.CurrentDirectory = root;
    File.WriteAllText("powercfg.exe", "untrusted placeholder");
    File.WriteAllText("winget.exe", "untrusted placeholder");
    var power = PowerControl.PowerCfgStart("/getactivescheme");
    Check(power.FileName == Path.Combine(Environment.SystemDirectory, "powercfg.exe") &&
        power.WorkingDirectory == Environment.SystemDirectory && !power.UseShellExecute &&
        power.Arguments.Length == 0 && power.ArgumentList.SequenceEqual(["/getactivescheme"]), "powercfg search");
    using var query = Process.Start(power)!;
    Check(query.WaitForExit(8000) && query.ExitCode == 0, "Read-only system powercfg failed");
    foreach (var invalid in new[] { "", "invalid", Guid.Empty.ToString(), Guid.NewGuid() + " /list" })
        Throws<ArgumentException>(() => PowerControl.ReadModes(invalid));
    var state = (Ac: 2, Dc: 0);
    var writes = 0;
    Throws<IOException>(() => PowerControl.ApplyVerified(4, 4, () => state, (ac, dc) =>
    {
        state.Ac = ac;
        if (++writes == 1) throw new IOException("DC write failed");
        state.Dc = dc;
    }));
    Check(writes == 2 && state == (2, 0), "AC/DC rollback failed");
    Throws<InvalidOperationException>(() => PowerControl.ApplyVerified(4, 4, () => state,
        (ac, dc) => state = (ac, ac == 4 ? 0 : dc)));
    Check(state == (2, 0), "Verification failure did not roll back");
    Console.WriteLine("PASS 05 system path, GUID validation, read-only query and AC/DC rollback");

    const string name = "Microsoft.DesktopAppInstaller_1.2.3.4_x64__8wekyb3d8bbwe";
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", name);
    var exe = TrustedWinGet.Candidate(name, TrustedWinGet.Origin.Store, directory);
    Check(exe == Path.Combine(directory, "winget.exe"), "Store path");
    Check(TrustedWinGet.Candidate(name, TrustedWinGet.Origin.Inbox, directory) == exe, "Inbox path");
    Check(TrustedWinGet.Candidate(name, (TrustedWinGet.Origin)5, directory) == null, "Developer package accepted");
    Check(TrustedWinGet.Candidate(name, TrustedWinGet.Origin.Store, root) == null, "User package accepted");
    Check(TrustedWinGet.Candidate(name.Replace("8wekyb3d8bbwe", "other"), TrustedWinGet.Origin.Store,
        directory.Replace("8wekyb3d8bbwe", "other")) == null, "Wrong publisher");
    Check(SensorService.PawnIoStart(null) == null && SensorService.PawnIoStart("winget") == null, "Fallback must not launch");
    var install = SensorService.PawnIoStart(exe)!;
    Check(install.FileName == exe && !install.UseShellExecute && install.ArgumentList.Take(6)
        .SequenceEqual(["install", "--id", "namazso.PawnIO", "--exact", "--source", "winget"]), "Wrong WinGet invocation");
    var actual = TrustedWinGet.Resolve();
    Check(actual == null || (actual != Path.Combine(root, "winget.exe") && File.Exists(actual)), "Untrusted client");
    Console.WriteLine("PASS 06 package origin, source and fallback. Live resolution: " +
        (actual == null ? "manual" : "protected App Installer"));
}
finally { Environment.CurrentDirectory = cwd; }

var log = Path.Combine(root, "private", "crash.log");
var acl = new DirectorySecurity();
acl.SetAccessRuleProtection(true, false);
acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
new DirectoryInfo(Path.GetDirectoryName(log)!).Create(acl);
Check(CrashLog.TryWrite(log, "first") && CrashLog.TryWrite(log, "next") && File.ReadAllText(log) == "firstnext", "append");
using (File.OpenRead(log)) Check(!CrashLog.TryWrite(log, "locked"), "locked log modified");
File.WriteAllText(log, new string('x', CrashLog.Limit));
Check(CrashLog.TryWrite(log, "rotated") && File.ReadAllText(log) == "rotated", "rotation");
Check(!CrashLog.TryWrite(Path.Combine(root, "junction", "crash.log"), "unsafe"), "junction accepted");
Check(!CrashLog.TryWrite(Path.Combine(root, "links", "crash.log"), "unsafe"), "hard link accepted");
Check(File.ReadAllText(Path.Combine(root, "real", "crash.log")) == "sentinel", "foreign file changed");
var unsafeAcl = new DirectorySecurity();
unsafeAcl.SetOwner(identity.User!);
unsafeAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
    FileSystemRights.Modify, AccessControlType.Allow));
Check(!CrashLog.SafeAcl(unsafeAcl, identity.User!), "broad write ACL accepted");
var restricted = new DirectoryInfo(Path.Combine(root, "restricted"));
if (elevated)
{
    restricted.Create(UpdateStorage.PrivateAcl());
    Check(CrashLog.TryWrite(Path.Combine(restricted.FullName, "crash.log"), "admin"), "admin-only log");
}
else
{
    var readOnly = new DirectorySecurity();
    readOnly.SetAccessRuleProtection(true, false);
    readOnly.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ReadAndExecute |
        FileSystemRights.Delete, AccessControlType.Allow));
    restricted.Create(readOnly);
    Check(!CrashLog.TryWrite(Path.Combine(restricted.FullName, "crash.log"), "denied"), "read-only log");
}
Console.WriteLine($"PASS 03 append, locked file, rotation, junction, hard link and {role} permissions");

static async Task<string?> Decode(byte[] data) =>
    await App.ReadMessageAsync(new MemoryStream(data), CancellationToken.None);
Check((await Decode(Encoding.UTF8.GetBytes(new string('я', 128) + "\r\n")))?.Length == 128, "256-byte UTF-8");
Check(await Decode(Encoding.UTF8.GetBytes(new string('я', 129) + "\n")) == null, "oversized UTF-8");
Check(await Decode([0xff, 10]) == null && await Decode("eco|-|-"u8.ToArray()) == null, "invalid UTF-8 or incomplete request");
Check(App.ReadTimeout == TimeSpan.FromSeconds(5), "Wrong timeout");
var pipeName = "CBS.Tests." + Guid.NewGuid().ToString("N");
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var calls = 0;
var server = App.CommandServerLoopAsync(pipeName, command =>
{
    Interlocked.Increment(ref calls);
    return Task.FromResult(command.Profile == "eco" ? 0 : 2);
}, stop.Token);
async Task<NamedPipeClientStream> Connect()
{
    var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
        PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
    await client.ConnectAsync(7000, stop.Token);
    return client;
}
async Task<string?> Send(string data)
{
    using var client = await Connect();
    await client.WriteAsync(Encoding.ASCII.GetBytes(data), stop.Token);
    return await App.ReadMessageAsync(client, stop.Token);
}
Check(await Send("eco|-|-".PadRight(256) + "\r\n") == "0", "valid 256-byte command rejected");
Check(await Send("eco|-|-".PadRight(257)) == "1" && calls == 1, "oversize prefix dispatched");
using (var stalled = await Connect())
{
    var elapsed = Stopwatch.StartNew();
    await stalled.WriteAsync("eco"u8.ToArray(), stop.Token);
    await Task.Delay(1000, stop.Token);
    await stalled.WriteAsync("|-|- "u8.ToArray(), stop.Token);
    Check(await Send("eco|-|-\n") == "0" && elapsed.Elapsed.TotalSeconds is >= 4 and < 8, "stalled client blocked next request");
}
Check(calls == 2, "partial request was dispatched");
using (var interrupted = await Connect())
{
    await interrupted.WriteAsync("eco"u8.ToArray(), stop.Token);
    stop.Cancel();
    await server.WaitAsync(TimeSpan.FromSeconds(2));
}
Console.WriteLine("PASS 08 bounded UTF-8, CRLF, timeout, next client and shutdown");
