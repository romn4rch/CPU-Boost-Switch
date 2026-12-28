using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using CPUBoostSwitch;

static void Check(bool condition, string? message)
{
    if (!condition) throw new Exception(message ?? "Unexpected failure");
}

var folder = Directory.CreateTempSubdirectory("CBS-settings-");
var path = Path.Combine(folder.FullName, "settings.json");
try
{
    var store = new SettingsStore(path);
    using var user = WindowsIdentity.GetCurrent();
    var acl = new DirectorySecurity();
    acl.SetOwner(user.User!);
    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
        FileSystemRights.Write, AccessControlType.Allow));
    Check(!SettingsFile.IsUserDirectory(acl, user.User!), "broad ACL accepted");
    Console.WriteLine("PASS unsafe directory ACL rejected");
    var settings = store.Load();
    File.WriteAllText(path + ".tmp", "untouched");
    Check(store.Save(settings), store.LastSaveError);
    var original = File.ReadAllBytes(path);
    settings.LastPreset = "max";
    Check(store.Save(settings), store.LastSaveError);
    Check(File.ReadAllBytes(path + ".bak").SequenceEqual(original), "backup");
    Check(File.ReadAllText(path + ".tmp") == "untouched", "fixed temp modified");
    Console.WriteLine("PASS first save, replacement, previous copy, unrelated temp");

    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        settings.LastPreset = "eco";
        Check(!store.Save(settings), "locked target replaced");
        Check(Directory.GetFiles(folder.FullName, "*.tmp").Length == 1, "orphan temp");
    }
    Check(new SettingsStore(path).Load().LastPreset == "max", "locked save lost primary");
    Check(store.Save(settings), store.LastSaveError);
    Console.WriteLine("PASS locked replacement, cleanup and retry");

    var stale = new SettingsStore(path);
    var staleData = stale.Load();
    settings.LastPreset = "balance";
    Parallel.For(0, 12, _ => Check(store.Save(settings), store.LastSaveError));
    Check(!stale.Save(staleData), "stale writer clobbered data");
    Check(new SettingsStore(path).Load().LastPreset == "balance", "lost latest change");
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var blocked = new SettingsStore(path);
        var fallback = blocked.Load();
        Check(blocked.LoadWarning != null && !blocked.Save(fallback), "read failure allowed save");
    }
    Console.WriteLine("PASS concurrent saves, stale store and unreadable file");

    File.WriteAllText(path, "{");
    var recovered = new SettingsStore(path);
    var restored = recovered.Load();
    Check(recovered.RecoveredBackup && recovered.LoadWarning != null && restored.LastPreset == "eco", "backup not recovered");
    Check(Directory.GetFiles(folder.FullName, "settings.corrupt-*").Length == 1, "bad data lost");
    Check(recovered.Save(restored), recovered.LastSaveError);
    Console.WriteLine("PASS corrupt primary recovery");
    await GameCases.Run(path);
    Check(new SettingsStore(path).Load().GameOverride == null, "discard was not persisted");
    if (Environment.GetEnvironmentVariable("CBS_TEST_JUNCTION") is { } junction)
    {
        var unsafeStore = new SettingsStore(Path.Combine(junction, "settings.json"));
        var defaults = unsafeStore.Load();
        Check(unsafeStore.LoadWarning != null && !unsafeStore.Save(defaults), "junction accepted");
        Console.WriteLine("PASS junction rejected");
    }
}
finally
{
    foreach (var file in folder.GetFiles()) file.Delete();
    folder.Delete();
}
