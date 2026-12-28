using System.Diagnostics;

namespace CPUBoostSwitch;

// Process boundaries are injectable. Tests use real files and the same verification,
// replacement and rollback code, without running an installer on the test machine.
internal static class UpdateTransaction
{
    internal static void Apply(string target, string payload, string backup, bool installed,
        Func<bool> waitForExit, Func<ReleaseManifest> revalidate, Func<int> runSetup, Action startAndConfirm)
    {
        if (!waitForExit()) throw new TimeoutException("The old application did not exit.");
        var manifest = revalidate();
        if (installed)
        {
            using var setup = ReleaseManifest.OpenVerified(payload, manifest.SetupHash);
            var code = runSetup();
            if (code != 0) throw new InvalidOperationException($"Inno Setup exit code {code}.");
            // The installed app must be byte-identical to the signed portable asset.
            using var app = ReleaseManifest.OpenVerified(target, manifest.PortableHash);
            startAndConfirm();
            return;
        }

        using (ReleaseManifest.OpenVerified(payload, manifest.PortableHash)) { }
        if (File.Exists(backup)) throw new IOException("An update backup already exists.");
        try
        {
            File.Replace(payload, target, backup);
            using var app = ReleaseManifest.OpenVerified(target, manifest.PortableHash);
            startAndConfirm();
        }
        catch (Exception failure)
        {
            // ReplaceFile can move the old file even when it reports an error.
            if (!File.Exists(backup)) throw;
            if (failure is TimeoutException)
                throw new IOException($"Startup not confirmed. Check the running application. Backup: {backup}", failure);
            try
            {
                if (File.Exists(target)) File.Replace(backup, target, null);
                else File.Move(backup, target);
            }
            catch (Exception rollback)
            {
                throw new IOException($"{failure.Message} Rollback failed: {rollback.Message} Backup: {backup}", failure);
            }
            throw new IOException($"{failure.Message} Previous version restored.", failure);
        }
        File.Delete(backup);
    }

    internal static int Install(string setup, string destination)
    {
        var start = new ProcessStartInfo(setup) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setup)! };
        foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-",
                     "/NORESTARTAPPLICATIONS", "/RESTARTEXITCODE=3010", "/DIR=" + destination })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start Inno Setup.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
