using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace CPUBoostSwitch;

// Run a copy of the current single-file application before WPF startup. No
// destination, executable path or command line is accepted from the command line.
internal sealed class UpdateStage(string folder)
{
    internal const string Switch = "--apply-update";
    private const string ReadyVariable = "CBS_UPDATE_READY";
    internal string Sums => Path.Combine(folder, "SHA256SUMS.txt");
    internal string Signature => Sums + ".sig";
    internal string Payload => Path.Combine(folder, "payload.exe");
    private string Worker => Path.Combine(folder, "worker.exe");
    private string RequestPath => Path.Combine(folder, "request.json");
    private string Backup => Path.Combine(folder, "previous.exe");

    private sealed record Request(int Parent, string FileName, Version Version, bool Installed);

    internal ReleaseManifest Verify(Version version, string key) =>
        ReleaseManifest.Verify(UpdateService.CurrentVersion, version,
            File.ReadAllBytes(Sums), File.ReadAllBytes(Signature), key);

    internal void StartWorker(string exe, Version version, bool installed)
    {
        using (var output = File.Open(RequestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(output, new Request(Environment.ProcessId, Path.GetFileName(exe), version, installed));
        using var current = File.OpenRead(exe);
        using (var copy = File.Open(Worker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            current.CopyTo(copy);
        current.Position = 0;
        using var verified = ReleaseManifest.OpenVerified(Worker, Convert.ToHexString(SHA256.HashData(current)));
        using var process = Process.Start(new ProcessStartInfo(Worker)
        {
            UseShellExecute = false, WorkingDirectory = folder, ArgumentList = { Switch }
        }) ?? throw new IOException("Cannot start update worker.");
    }

    internal static void RunWorker()
    {
        var self = Environment.ProcessPath!;
        var folder = Path.GetDirectoryName(self)!;
        var stage = new UpdateStage(folder);
        UpdateStorage.CheckTarget(self);
        UpdateStorage.CheckStage(folder);
        if (!string.Equals(self, stage.Worker, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid update worker location.");
        foreach (var path in new[] { stage.RequestPath, stage.Sums, stage.Signature, stage.Payload })
            UpdateStorage.CheckFile(path);

        var request = JsonSerializer.Deserialize<Request>(File.ReadAllBytes(stage.RequestPath))
            ?? throw new InvalidDataException();
        if (request.FileName != Path.GetFileName(request.FileName) ||
            request.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !request.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid application name.");
        var destination = Directory.GetParent(folder)!.FullName;
        var target = Path.Combine(destination, request.FileName);
        try
        {
            var manifest = stage.Verify(request.Version, ReleaseManifest.PinnedKey());
            UpdateTransaction.Apply(target, stage.Payload, stage.Backup, manifest, request.Installed,
                () =>
                {
                    if (!WaitForParent(request.Parent)) return false;
                    UpdateStorage.CheckTarget(target);
                    if (UpdateService.IsInstalledCopy(target) != request.Installed)
                        throw new IOException("Installation changed during the update.");
                    // Reject a stale request if another updater replaced this app.
                    using var original = File.OpenRead(self);
                    using var check = ReleaseManifest.OpenVerified(target, Convert.ToHexString(SHA256.HashData(original)));
                    return true;
                },
                () => UpdateTransaction.Install(stage.Payload, destination),
                () => Restart(target, request.Version));
        }
        finally { stage.Cleanup(true); }
    }

    private static bool WaitForParent(int id)
    {
        Process parent;
        try { parent = Process.GetProcessById(id); }
        catch (ArgumentException) { return true; } // Already exited.
        using (parent) return parent.WaitForExit(60_000);
    }

    private static void Restart(string target, Version version)
    {
        UpdateStorage.CheckTarget(target);
        var file = FileVersionInfo.GetVersionInfo(target);
        if (new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart) != version)
            throw new InvalidDataException("Installed version mismatch.");
        var nonce = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, "CBS.Ready." + nonce, out var created);
        if (!created) throw new IOException("Update event already exists.");
        var start = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)! };
        start.Environment[ReadyVariable] = nonce;
        using var app = Process.Start(start) ?? throw new IOException("Could not restart the application.");
        for (int i = 0; i < 300; i++)
        {
            if (ready.WaitOne(100)) return;
            if (app.HasExited) throw new IOException($"New application exited early ({app.ExitCode}).");
        }
        throw new TimeoutException("New application did not confirm startup.");
    }

    internal static void ConfirmStartup()
    {
        var nonce = Environment.GetEnvironmentVariable(ReadyVariable);
        Environment.SetEnvironmentVariable(ReadyVariable, null);
        if (!Guid.TryParseExact(nonce, "N", out _)) return;
        if (EventWaitHandle.TryOpenExisting("CBS.Ready." + nonce, out var ready))
            using (ready) ready.Set();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string path, string? newName, int flags);

    internal void Cleanup(bool running)
    {
        foreach (var path in new[] { Payload, Sums, Signature, RequestPath })
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        // The running worker cannot delete itself. Never schedule deletion of a backup.
        if (running)
        {
            const int delayUntilReboot = 4;
            MoveFileEx(Worker, null, delayUntilReboot);
            if (!File.Exists(Backup)) MoveFileEx(folder, null, delayUntilReboot);
            return;
        }
        try { File.Delete(Worker); Directory.Delete(folder); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
