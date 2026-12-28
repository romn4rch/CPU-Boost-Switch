namespace CPUBoostSwitch;

/// <summary>
/// Команды командной строки и ручное переопределение режима (3.3.0).
/// Приоритет: ручная команда (--boost) → режим игры → профиль.
/// </summary>
public partial class MainWindow
{
    private (int Ac, int Dc)? _manualTarget;
    private string? _manualGame;

    /// <summary>Выполняет команду и возвращает код выхода для вызвавшего процесса.</summary>
    internal Task<int> ExecuteCommandAsync(CliCommand command) =>
        _commands.ExecuteAsync(() => ExecuteReadyAsync(command), TimeSpan.FromSeconds(15));

    private async Task<int> ExecuteReadyAsync(CliCommand command)
    {
        if (_modes is null || _realExit) return CliCommand.ExitFailed;

        if (command.Profile is { } profile)
        {
            ClearManualOverride();
            var applied = await ApplyPresetAsync(profile, L("Выбран режим «{0}»", PresetName(profile)) + " (CLI)", quiet: true);
            if (!applied) return CliCommand.ExitFailed;
            ShowOsd("CPU Boost Switch", PresetName(profile), OsdGreen);
            return CliCommand.ExitOk;
        }

        var current = _modes ?? (0, 0);
        var ac = command.Ac ?? current.Ac;
        var dc = command.Dc ?? current.Dc;
        var description = L("От сети: {0} ({1})   ·   От батареи: {2} ({3})", ModeDescription(ac), ac, ModeDescription(dc), dc) + " (CLI)";
        // preset = null: ручной режим не запоминается как профиль для входа в Windows.
        if (!await ApplyModesAsync(ac, dc, description, quiet: true)) return CliCommand.ExitFailed;
        _manualTarget = (ac, dc);
        _manualGame = _gameWasRunning ? _boostSource : null;
        ShowOsd("CPU Boost Switch", L("Сеть: {0} · Батарея: {1}", ac, dc), OsdBlue);
        return CliCommand.ExitOk;
    }

    /// <summary>
    /// Ручной режим, если он ещё действует. Он сбрасывается, когда режим сменили другим способом
    /// (профиль, горячая клавиша, термозащита) или началась другая игровая сессия.
    /// </summary>
    private (int Ac, int Dc)? ActiveManualTarget()
    {
        if (_manualTarget is not { } manual) return null;
        if (_modes != manual || !string.Equals(_boostSource, _manualGame, StringComparison.OrdinalIgnoreCase))
        {
            ClearManualOverride();
            return null;
        }
        return manual;
    }

    private void ClearManualOverride()
    {
        _manualTarget = null;
        _manualGame = null;
    }
}
