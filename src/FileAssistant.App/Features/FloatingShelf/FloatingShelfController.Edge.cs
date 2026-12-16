using System.Text.Json;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Persistence;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfController
{
    private FloatingShelfDisplayWatch? displayWatch;
    private double? movingRatio;
    private double sessionRatio = .5;
    private string[] suspendedSelection = [];
    private bool displayRefreshQueued;
    private static string ReferencePath => Path.Combine(App.ProfileDirectory, "floating-shelf.json");

    private void RestoreDock()
    {
        displayWatch ??= new(App.WindowHandle, QueueDisplayRefresh);
        dockScreen = FloatingShelfDisplayWatch.Resolve(settings.FixedEdge ? settings.DockMonitor : null);
        if (dock is null)
        {
            dockMode = FloatingShelfSurface.Indicator;
            dock = CreateWindow(dockMode);
            dock.RestoreSelection(suspendedSelection);
            suspendedSelection = [];
        }
    }

    private void QueueDisplayRefresh()
    {
        if (displayRefreshQueued || disposed) return;
        displayRefreshQueued = App.DispatcherQueue.TryEnqueue(() =>
        {
            displayRefreshQueued = false;
            if (!CanOpen || dock is null || !settings.FixedEdge || movingRatio.HasValue) return;
            try
            {
                RestoreDock();
                RenderDock(animate: true);
            }
            catch (Exception error) { App.LogWarning("FloatingShelf.Display", error); }
        });
    }

    private void MoveDock(int x, int y, int pointerOffset, bool finished)
    {
        if (!CanOpen || dock is null) return;
        var screen = FloatingShelfHook.GetScreen(x, y);
        dockScreen = screen;
        movingRatio = Math.Clamp((double)(y - pointerOffset - screen.WorkTop) / Math.Max(1, screen.WorkBottom - screen.WorkTop), 0, 1);
        left = x < screen.WorkLeft + (screen.WorkRight - screen.WorkLeft) / 2;
        dock.MoveToEdge(DockBounds(screen, dockMode, left), left);
        if (!finished) return;
        double ratio = movingRatio.Value;
        movingRatio = null;
        if (!settings.FixedEdge)
        {
            sessionRatio = ratio;
            RenderDock();
            Interact();
            return;
        }
        var side = left ? FloatingShelfDockSide.Left : FloatingShelfDockSide.Right;
        string? monitor = FloatingShelfDisplayWatch.Identify(screen);
        _ = App.SavePreferenceAsync(s => s with { FloatingShelf = s.FloatingShelf with
        {
            DockMonitor = monitor, DockHeightRatio = ratio, LastDockSide = side,
            DockSide = s.FloatingShelf.DockSide == FloatingShelfDockSide.LastUsed ? FloatingShelfDockSide.LastUsed : side
        } });
        // The panel title owns the pointer capture. Rebuild its mirrored layout only after release.
        if (dockMode != FloatingShelfSurface.Indicator)
            App.DispatcherQueue.TryEnqueue(() => RenderDock(animate: true));
        Interact();
    }

    private void ConfigureReferences(FloatingShelfSettings value)
    {
        try
        {
            if (!value.RememberReferences)
            {
                if (settings.RememberReferences) File.Delete(ReferencePath);
                return;
            }
            if (settings.RememberReferences || !File.Exists(ReferencePath)) return;
            // Staging owns mirrored entries. Restoring them independently could resurrect removals.
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(ReferencePath)) ?? [];
            model.MergeStaging(paths.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Take(FloatingShelfModel.Capacity).Select(path => new FloatingShelfEntry(path, false, null, FloatingShelfEntryState.Unavailable)));
        }
        catch (Exception error) { App.LogWarning("FloatingShelf.Restore", error); }
    }

    private void SaveReferences()
    {
        try
        {
            var paths = model.Entries.Select(entry => entry.Path).Where(path => !mirrored.Contains(path)).ToArray();
            if (paths.Length == 0) File.Delete(ReferencePath);
            else AtomicFile.WriteStream(ReferencePath, stream => JsonSerializer.Serialize(stream, paths));
        }
        catch (Exception error) { App.LogWarning("FloatingShelf.Save", error); }
    }
}
