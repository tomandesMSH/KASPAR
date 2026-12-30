namespace KASPAR.Services;

/// <summary>
/// Runs the actions behind the buttons one after another. WinUI throws when a second ContentDialog is shown, and an
/// exception in an async void handler closes the app, so everything that opens a dialog goes through here.
/// Only for the thread of the window.
/// </summary>
/// <param name="isDialogOpen">Whether the running action has a dialog on screen.</param>
/// <param name="onError">Gets what an action throws; the queue goes on with the next one.</param>
internal sealed class ActionQueue(Func<bool> isDialogOpen, Action<Exception> onError)
{
    private readonly SemaphoreSlim _turn = new(1);
    private readonly HashSet<string> _waiting = [];
    private string? _running;

    /// <summary>Runs the action once all earlier ones are done, dialogs included. Never throws.</summary>
    /// <param name="key">
    /// Names the button. A second click on it is dropped until the dialog of the first is there: a tool that takes a
    /// moment to load would otherwise open again after it was closed.
    /// </param>
    public async Task RunAsync(string key, Func<Task> action)
    {
        if ((_running == key && !isDialogOpen()) || !_waiting.Add(key))
        {
            return;
        }

        await _turn.WaitAsync();
        _waiting.Remove(key);
        _running = key;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            onError(ex);
        }
        finally
        {
            _running = null;
            _turn.Release();
        }
    }
}
