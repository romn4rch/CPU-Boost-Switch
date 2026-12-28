using System.IO;
using CPUBoostSwitch;

internal static class GameCases
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static async Task ExpectFailure(Func<Task> action)
    {
        try { await action(); }
        catch (IOException) { return; }
        throw new Exception("Expected recovery to fail");
    }

    public static async Task Run(string path)
    {
        var store = new SettingsStore(path);
        var data = store.Load();
        var power = new FakePower();
        var recovery = new GameProfileRecovery(store, data, power);
        var original = power.Current;
        var extras = power.Values;
        var requested = new PowerExtras(100, 100, null, null);

        void Prepare() => recovery.Prepare(power.Scheme, original, extras, "test", (4, 4), requested);
        void Restart()
        {
            store = new SettingsStore(path);
            data = store.Load();
            Check(data.GameOverride is { Ac: 2, Dc: 0 }, "lost original snapshot across restart");
            recovery = new GameProfileRecovery(store, data, power);
        }

        using (File.OpenRead(path))
        {
            await ExpectFailure(() => { Prepare(); return Task.CompletedTask; });
            Check(data.GameOverride == null && power.Writes == 0, "unsafe apply after save failure");
        }
        Prepare();
        Restart();
        power.Current = (4, 4);
        power.Values = requested;
        recovery.Prepare(power.Scheme, power.Current, power.Values, "second", (5, 5), requested);
        power.Current = (5, 5);
        Restart();
        Check(data.GameOverride!.Target == (5, 5), "updated game target not durable");
        Console.WriteLine("PASS save before applying, restart and target change");

        power.FailModes = true;
        await ExpectFailure(() => recovery.RestoreAsync(null));
        Check(data.GameOverride != null, "exception dropped live snapshot");
        Restart();
        power.FailModes = false;
        power.Partial = true;
        await ExpectFailure(() => recovery.RestoreAsync(null));
        Restart();
        Check(power.Current == original && power.Values.ThrottleDc == 100, "expected partial recovery");
        var writes = power.ModeWrites;
        power.Partial = false;
        Check(await recovery.RestoreAsync(null) == RestoreResult.Restored, "retry failed");
        Check(power.LastExtras == new PowerExtras(null, 70, null, null), "rewrote completed fields");
        Check(power.ModeWrites == writes && power.Values == extras, "replayed completed mode change");
        Check(data.GameOverride == null && new SettingsStore(path).Load().GameOverride == null, "snapshot not cleared");
        Console.WriteLine("PASS exception, partial extras, retry after restart and durable clear");

        Prepare();
        power.Current = (4, 4);
        power.Values = requested;
        power.IgnoreWrite = true;
        await ExpectFailure(() => recovery.RestoreAsync(null));
        Restart();
        power.IgnoreWrite = false;
        using (File.OpenRead(path))
        {
            await ExpectFailure(() => recovery.RestoreAsync(null));
            Check(data.GameOverride != null, "failed clear dropped live snapshot");
        }
        Restart();
        writes = power.Writes;
        await recovery.RestoreAsync(null);
        Check(power.Writes == writes && data.GameOverride == null, "cleanup replayed power writes");
        Console.WriteLine("PASS read-back mismatch and failed final save");

        Prepare();
        power.Current = (4, 4);
        power.Values = requested;
        power.Partial = true;
        await ExpectFailure(() => recovery.RestoreAsync(new PowerSnapshot { Ac = 1, Dc = 1 }));
        Restart();
        power.Partial = false;
        await recovery.RestoreAsync(new PowerSnapshot { Ac = 6, Dc = 6 });
        Check(power.Current == (1, 1) && power.Values == extras, "lost AutoPower restore intent");
        Console.WriteLine("PASS persisted AutoPower destination");

        Prepare();
        power.Current = (3, 3);
        writes = power.Writes;
        Check(await recovery.RestoreAsync(null) == RestoreResult.ChangedExternally, "manual mode overwritten");
        Restart();
        power.Current = (4, 4);
        power.Values = requested with { ThrottleAc = 82 };
        Check(await recovery.RestoreAsync(null) == RestoreResult.ChangedExternally, "manual extras overwritten");
        power.Scheme = new PowerScheme(Guid.NewGuid().ToString(), "other");
        Check(await recovery.RestoreAsync(null) == RestoreResult.ChangedExternally, "changed scheme overwritten");
        Check(power.Writes == writes && data.GameOverride != null, "manual change lost");
        using (File.OpenRead(path))
            Check(!store.SaveGameOverride(data, null) && data.GameOverride != null, "failed discard lost snapshot");
        Check(store.SaveGameOverride(data, null), "discard failed");
        Console.WriteLine("PASS manual edits, scheme change and explicit discard");

        var legacy = new GameSnapshot { Scheme = power.Scheme.Guid, Ac = 2, Dc = 0 };
        Check(store.SaveGameOverride(data, legacy), "legacy save failed");
        power.Current = (2, 2);
        Restart();
        Check(await recovery.RestoreAsync(null) == RestoreResult.Restored && power.Current == original, "legacy target");
        Console.WriteLine("PASS 3.2 snapshot with implicit target");

        // The previous good copy can contain a snapshot already cleared from the primary.
        File.WriteAllText(path, "{");
        Restart();
        Check(data.GameOverride!.NeedsApproval, "stale backup could be replayed automatically");
        Check(store.Save(data), "could not persist recovery policy");
        Restart();
        Check(data.GameOverride!.NeedsApproval, "lost approval requirement after reload");
        Check(store.SaveGameOverride(data, null), "could not discard recovered backup");
        Console.WriteLine("PASS backup snapshot requires confirmation across restarts");
    }

    private sealed class FakePower : IGamePower
    {
        public PowerScheme Scheme = new(Guid.NewGuid().ToString(), "test");
        public (int Ac, int Dc) Current = (2, 0);
        public PowerExtras Values = new(90, 70, null, null);
        public PowerExtras? LastExtras;
        public int ModeWrites, Writes;
        public bool FailModes, Partial, IgnoreWrite;
        public PowerScheme Active() => Scheme;
        public (int Ac, int Dc) Modes(string scheme) => Current;
        public PowerExtras Extras(string scheme) => Values;
        public void SetModes(string scheme, int ac, int dc)
        {
            Writes++;
            ModeWrites++;
            if (FailModes) throw new IOException("blocked");
            if (!IgnoreWrite) Current = (ac, dc);
        }
        public string? SetExtras(string scheme, PowerExtras extras)
        {
            Writes++;
            LastExtras = extras;
            Values = Values with { ThrottleAc = extras.ThrottleAc ?? Values.ThrottleAc };
            if (Partial) return "partial";
            Values = Values with { ThrottleDc = extras.ThrottleDc ?? Values.ThrottleDc };
            return null;
        }
    }
}
