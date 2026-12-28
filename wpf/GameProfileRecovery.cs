using System.Globalization;

namespace CPUBoostSwitch;

internal enum RestoreResult { Restored, ChangedExternally }

internal interface IGamePower
{
    PowerScheme Active();
    (int Ac, int Dc) Modes(string scheme);
    PowerExtras Extras(string scheme);
    void SetModes(string scheme, int ac, int dc);
    string? SetExtras(string scheme, PowerExtras extras);
}

internal sealed class WindowsGamePower : IGamePower
{
    public PowerScheme Active() => PowerControl.GetActiveScheme();
    public (int Ac, int Dc) Modes(string scheme) => PowerControl.ReadModes(scheme);
    public PowerExtras Extras(string scheme) => PowerControl.ReadExtras(scheme);
    public void SetModes(string scheme, int ac, int dc) => PowerControl.ApplyModes(scheme, ac, dc);
    public string? SetExtras(string scheme, PowerExtras extras) => PowerControl.WriteExtras(scheme, extras);
}

internal sealed class GameProfileRecovery(SettingsStore store, AppSettings settings, IGamePower power)
{
    private void Persist(GameSnapshot? next)
    {
        if (!store.SaveGameOverride(settings, next)) throw new IOException(store.LastSaveError);
    }

    // Called with fresh Windows values inside the normal apply guard, before the first write.
    public PowerExtras Prepare(PowerScheme scheme, (int Ac, int Dc) current, PowerExtras extras,
        string game, (int Ac, int Dc) target, PowerExtras requested)
    {
        var snapshot = settings.GameOverride?.Copy();
        if (snapshot is null)
        {
            snapshot = new GameSnapshot
            {
                Scheme = scheme.Guid, Name = scheme.Name, Ac = current.Ac, Dc = current.Dc,
                SavedAt = DateTime.Now.ToString("O", CultureInfo.InvariantCulture)
            };
            snapshot.SetExtras(extras);
        }
        else if (snapshot.Restore != null || !SameScheme(snapshot, scheme) ||
                 (current != snapshot.Target && current != (snapshot.PreviousAc, snapshot.PreviousDc)))
            throw new InvalidOperationException("Схема или режим изменены. Снимок сохранён.");

        // Never override an extra that cannot subsequently be restored.
        var applied = new PowerExtras(
            snapshot.ThrottleAc.HasValue ? requested.ThrottleAc : null,
            snapshot.ThrottleDc.HasValue ? requested.ThrottleDc : null,
            snapshot.CoolingAc.HasValue ? requested.CoolingAc : null,
            snapshot.CoolingDc.HasValue ? requested.CoolingDc : null);
        snapshot.Game = game;
        snapshot.PreviousAc = current.Ac;
        snapshot.PreviousDc = current.Dc;
        snapshot.TargetAc = target.Ac;
        snapshot.TargetDc = target.Dc;
        snapshot.GameExtras = Merge(applied, snapshot.GameExtras ?? PowerExtras.None);
        Persist(snapshot);
        return applied;
    }

    public async Task<RestoreResult> RestoreAsync(PowerSnapshot? automatic)
    {
        var snapshot = settings.GameOverride?.Copy() ?? throw new InvalidOperationException();
        if (!Guid.TryParse(snapshot.Scheme, out _) || snapshot.Ac is < 0 or > 6 || snapshot.Dc is < 0 or > 6)
            throw new InvalidDataException("Invalid game snapshot.");

        // Persist the selected restore values before changing AC/DC. A restart after
        // a partial write must resume the same operation even if the power source changed.
        if (snapshot.Restore is null)
        {
            snapshot.Restore = new PowerSnapshot { Ac = automatic?.Ac ?? snapshot.Ac, Dc = automatic?.Dc ?? snapshot.Dc };
            var original = snapshot.Extras;
            if (snapshot.GameExtras is { } written)
                original = new PowerExtras(written.ThrottleAc.HasValue ? original.ThrottleAc : null,
                    written.ThrottleDc.HasValue ? original.ThrottleDc : null,
                    written.CoolingAc.HasValue ? original.CoolingAc : null,
                    written.CoolingDc.HasValue ? original.CoolingDc : null);
            snapshot.Restore.SetExtras(Merge(automatic?.Extras ?? PowerExtras.None, original));
            Persist(snapshot);
        }
        var result = await Task.Run(() => Restore(snapshot, snapshot.Restore));
        if (result == RestoreResult.Restored) Persist(null);
        return result;
    }

    private static bool SameScheme(GameSnapshot snapshot, PowerScheme active) =>
        string.Equals(snapshot.Scheme, active.Guid, StringComparison.OrdinalIgnoreCase);

    private static PowerExtras Merge(PowerExtras first, PowerExtras fallback) =>
        new(first.ThrottleAc ?? fallback.ThrottleAc, first.ThrottleDc ?? fallback.ThrottleDc,
            first.CoolingAc ?? fallback.CoolingAc, first.CoolingDc ?? fallback.CoolingDc);

    private RestoreResult Restore(GameSnapshot snapshot, PowerSnapshot desired)
    {
        var id = snapshot.Scheme;
        if (desired.Ac is < 0 or > 6 || desired.Dc is < 0 or > 6)
            throw new InvalidDataException("Invalid restore modes.");
        if (!SameScheme(snapshot, power.Active())) return RestoreResult.ChangedExternally;
        var current = power.Modes(id);
        var target = (desired.Ac, desired.Dc);
        if (current != snapshot.Target && current != target && current != (snapshot.PreviousAc, snapshot.PreviousDc))
            return RestoreResult.ChangedExternally;

        var before = power.Extras(id);
        var changes = Difference(desired.Extras, before);
        if (snapshot.GameExtras is { } game && !changes.IsEmpty)
        {
            // An extra may still be original, still be the game's value or already restored.
            bool External(int? want, int? now, int? applied, int? original) =>
                want.HasValue && now.HasValue && now != applied && now != original;
            if (External(changes.ThrottleAc, before.ThrottleAc, game.ThrottleAc, snapshot.ThrottleAc) ||
                External(changes.ThrottleDc, before.ThrottleDc, game.ThrottleDc, snapshot.ThrottleDc) ||
                External(changes.CoolingAc, before.CoolingAc, game.CoolingAc, snapshot.CoolingAc) ||
                External(changes.CoolingDc, before.CoolingDc, game.CoolingDc, snapshot.CoolingDc))
                return RestoreResult.ChangedExternally;
        }

        if (current != target) power.SetModes(id, target.Ac, target.Dc);
        if (!changes.IsEmpty && power.SetExtras(id, changes) is { } warning)
            throw new IOException(warning);
        if (!SameScheme(snapshot, power.Active()) || power.Modes(id) != target ||
            !Difference(desired.Extras, power.Extras(id)).IsEmpty)
            throw new IOException("Windows не подтвердила восстановление игрового профиля.");
        return RestoreResult.Restored;
    }

    private static PowerExtras Difference(PowerExtras desired, PowerExtras actual) =>
        new(desired.ThrottleAc == actual.ThrottleAc ? null : desired.ThrottleAc,
            desired.ThrottleDc == actual.ThrottleDc ? null : desired.ThrottleDc,
            desired.CoolingAc == actual.CoolingAc ? null : desired.CoolingAc,
            desired.CoolingDc == actual.CoolingDc ? null : desired.CoolingDc);
}
