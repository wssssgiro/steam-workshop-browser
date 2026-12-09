namespace SteamWorkshopBrowser.Helpers;

/// <summary>Пауза между чанками/файлами. Отменяет ожидание через CancellationToken.</summary>
public sealed class PauseGate
{
    private readonly object _sync = new();
    private TaskCompletionSource _resume = CreateCompleted();

    public bool IsPaused { get; private set; }

    public async Task WaitIfPausedAsync(CancellationToken cancellationToken)
    {
        Task waitTask;
        lock (_sync)
        {
            if (!IsPaused)
            {
                return;
            }

            waitTask = _resume.Task;
        }

        await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (IsPaused)
            {
                return;
            }

            IsPaused = true;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource resume;
        lock (_sync)
        {
            if (!IsPaused)
            {
                return;
            }

            IsPaused = false;
            resume = _resume;
        }

        resume.TrySetResult();
    }

    private static TaskCompletionSource CreateCompleted()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}
