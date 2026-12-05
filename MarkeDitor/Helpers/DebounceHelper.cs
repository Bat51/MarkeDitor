using MarkeDitor.Services;

namespace MarkeDitor.Helpers;

/// <summary>
/// Runs an action once calls have stopped for <see cref="DelayMs"/>. The
/// action runs on the caller's synchronization context (the UI thread when
/// armed from it). An exception thrown by the action is logged and handed
/// to <c>onError</c>: it never escapes, because the continuation is an
/// async void and an escaping exception would take the process down.
/// </summary>
public sealed class DebounceHelper
{
    private readonly Action<Exception>? _onError;
    private CancellationTokenSource? _cts;

    public DebounceHelper(int delayMs, Action<Exception>? onError = null)
    {
        DelayMs = delayMs;
        _onError = onError;
    }

    public int DelayMs { get; set; }

    public bool IsPending => _cts != null;

    public void Debounce(Action action) =>
        Debounce(() => { action(); return Task.CompletedTask; });

    public async void Debounce(Func<Task> action)
    {
        Cancel();
        var cts = _cts = new CancellationTokenSource();

        try
        {
            await Task.Delay(DelayMs, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // superseded or cancelled
        }

        if (_cts != cts) return;
        _cts = null;
        cts.Dispose();

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            AppLog.Error("debounced action", ex);
            try { _onError?.Invoke(ex); } catch { /* reporting must not throw */ }
        }
    }

    public void Cancel()
    {
        var cts = _cts;
        _cts = null;
        if (cts == null) return;
        cts.Cancel();
        cts.Dispose();
    }
}
