namespace CPUBoostSwitch;

// The WPF dispatcher owns readiness and busy transitions. Waiters always
// recheck the current signal after resuming, including back-to-back operations.
internal sealed class CommandQueue
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private TaskCompletionSource _idle = NewSignal();
    private readonly CancellationTokenSource _shutdown = new();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void SetAvailable(bool available)
    {
        if (available) _idle.TrySetResult();
        else if (_idle.Task.IsCompleted) _idle = NewSignal();
    }

    internal void Stop() => _shutdown.Cancel();

    internal async Task<int> ExecuteAsync(Func<Task<int>> command, TimeSpan timeout)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        wait.CancelAfter(timeout);
        try
        {
            await _serial.WaitAsync(wait.Token);
            try
            {
                while (!_idle.Task.IsCompleted) await _idle.Task.WaitAsync(wait.Token);
                wait.Token.ThrowIfCancellationRequested();
                // Once a write starts, let its verification or rollback finish.
                return await command();
            }
            finally { _serial.Release(); }
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested) { return CliCommand.ExitFailed; }
    }
}
