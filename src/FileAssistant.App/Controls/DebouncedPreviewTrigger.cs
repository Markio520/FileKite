using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FileAssistant.App.Controls;

/// <summary>
/// Shared debounced plan-preview timer for operation inspector views (Convert, Copy/Organize).
/// </summary>
internal sealed class DebouncedPreviewTrigger
{
    private readonly FrameworkElement owner;
    private readonly DispatcherQueueTimer timer;
    private readonly Func<bool> isBlocked;
    private readonly Func<Task> executeAsync;
    private bool active;
    private bool pending;

    public DebouncedPreviewTrigger(
        FrameworkElement owner,
        int debounceMs,
        Func<bool> isBlocked,
        Func<Task> executeAsync)
    {
        this.owner = owner;
        this.isBlocked = isBlocked;
        this.executeAsync = executeAsync;
        timer = owner.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(debounceMs);
        timer.IsRepeating = false;
        timer.Tick += OnTick;
    }

    public bool IsPending => pending;

    public void SetActive(bool value, bool needsInitialPreview)
    {
        active = value;
        if (value && needsInitialPreview) Request();
        else if (!value) timer.Stop();
    }

    public void Request()
    {
        pending = true;
        if (active && owner.IsLoaded)
        {
            timer.Stop();
            timer.Start();
        }
    }

    public void OnBusyFinished(bool stillNeedsPreview)
    {
        if (!pending) return;
        if (stillNeedsPreview) Request();
        else
        {
            pending = false;
            timer.Stop();
        }
    }

    public void Stop() => timer.Stop();

    private async void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (!active || !owner.IsLoaded || !pending || isBlocked()) return;
        pending = false;
        await executeAsync();
    }
}
