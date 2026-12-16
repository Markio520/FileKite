using System.Runtime.InteropServices;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.FloatingShelf;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfWindow
{
    private const string InternalDragFormat = "FileKite.FloatingShelf.Source";
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource transfersStopped = new();
    private Action? finishDropDeferral, finishDragDeferral;
    private IReadOnlyList<string> draggedPaths = [];

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (disposed || receiving || e.DataView.Contains(InternalDragFormat))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }
        bool supported = e.DataView.Contains(StandardDataFormats.StorageItems);
        SetDropHover(supported);
        e.AcceptedOperation = supported ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.DragUIOverride.Caption = supported
            ? T("松手加入 · 只记录引用", "Release to add references")
            : T("请选择本地文件或文件夹", "Drop local files or folders");
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.None;
        e.Handled = true;
        if (disposed || receiving || !e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(InternalDragFormat)) return;
        finishDropDeferral = e.GetDeferral().Complete;
        receiving = true;
        using var timeout = BeginTransfer();
        IReadOnlyList<string> paths = [];
        string? transferError = null;
        try
        {
            paths = await FileInputSources.ReadAsync(e.DataView, timeout.Token).WaitAsync(timeout.Token);
            if (!disposed && paths.Count != 0) e.AcceptedOperation = DataPackageOperation.Copy;
        }
        catch (OperationCanceledException)
        {
            transferError = T("拖放来源未及时响应，未加入引用。", "The drag source did not respond in time. No references were added.");
        }
        catch (Exception error)
        {
            App.LogWarning("FloatingShelf.Drop", error);
            transferError = T("无法读取拖入的文件路径，请检查来源应用和文件的访问权限。", "The dropped file paths could not be read. Check access to the source app and files.");
        }
        finally
        {
            CompleteDeferral(ref finishDropDeferral);
        }
        // Release the waiting OLE source before checking paths or opening a second WinUI HWND.
        if (disposed || !App.DispatcherQueue.TryEnqueue(() => _ = FinishReceiveAsync(paths, transferError))) receiving = false;
    }

    private async Task FinishReceiveAsync(IReadOnlyList<string> paths, string? transferError)
    {
        try { if (!disposed) await receive(paths, transferError); }
        catch (Exception error) { App.LogWarning("FloatingShelf.Receive", error); }
        finally
        {
            receiving = false;
            SetDropHover(false);
        }
    }

    private void SetDropHover(bool value)
    {
        if (disposed || hoveringDrop == value) return;
        hoveringDrop = value;
        interact();
        UpdateFrameBrushes();
        if (surface == FloatingShelfSurface.Hand && !fading)
        {
            AnimateToRest();
        }
        // The controller checks dwell and shared monitor boundaries before expanding.
        QueueIndicatorUpdate();
    }

    private void WireDragSource(UIElement source, string path, bool useSelection)
    {
        source.CanDrag = true;
        source.DragStarting += async (_, e) => await StartDragAsync(e, path, useSelection);
        source.DropCompleted += (_, e) =>
        {
            bool copied = e.DropResult.HasFlag(DataPackageOperation.Copy);
            var exported = draggedPaths;
            draggedPaths = [];
            FinishDrag();
            if (copied && exported.Count != 0)
                frame.DispatcherQueue.TryEnqueue(() => { if (!disposed) dropped(exported); });
        };
    }

    private async Task StartDragAsync(DragStartingEventArgs e, string path, bool useSelection)
    {
        if (disposed || IsBusy)
        {
            e.Cancel = true;
            return;
        }
        finishDragDeferral = e.GetDeferral().Complete;
        dragging = true;
        interact();
        e.Cancel = true;
        using var timeout = BeginTransfer();
        bool ready = false;
        try
        {
            var requested = useSelection && selection.Contains(path)
                ? FloatingShelfModel.SendPaths(entries, selection)
                : [path];
            var folders = entries.Where(entry => entry.IsFolder).Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var valid = await validateDrag(requested).WaitAsync(timeout.Token);
            if (disposed) return;
            var items = new List<IStorageItem>(valid.Count);
            var exported = new List<string>(valid.Count);
            foreach (var candidate in valid)
            {
                try
                {
                    IStorageItem item = folders.Contains(candidate)
                        ? await StorageFolder.GetFolderFromPathAsync(candidate).AsTask(timeout.Token).WaitAsync(timeout.Token)
                        : await StorageFile.GetFileFromPathAsync(candidate).AsTask(timeout.Token).WaitAsync(timeout.Token);
                    if (disposed) return;
                    items.Add(item);
                    exported.Add(candidate);
                }
                catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
                {
                    // A path can disappear in between the model validation and the StorageItems request.
                    App.LogWarning("FloatingShelf.DragStorageItem", error);
                }
            }
            if (items.Count != valid.Count)
            {
                int skipped = requested.Length - items.Count;
                ShowTransferFeedback(T($"无法拖出 {skipped} 项，引用已保留。", $"{skipped} items could not be dragged and remain in the shelf."));
            }
            if (items.Count == 0) return;
            // The destination receives read-only paths and can opt into the standard Copy drop effect.
            e.Data.SetStorageItems(items, true);
            e.Data.SetData(InternalDragFormat, "FileKite");
            e.AllowedOperations = DataPackageOperation.Copy;
            draggedPaths = exported;
            e.Cancel = false;
            ready = true;
        }
        catch (OperationCanceledException)
        {
            ShowTransferFeedback(T("拖出准备超时，引用已保留。", "The drag preparation timed out. References remain in the shelf."));
        }
        catch (Exception error)
        {
            App.LogWarning("FloatingShelf.DragStarting", error);
            ShowTransferFeedback(T("无法拖出所选引用。", "The selected references could not be dragged."));
        }
        finally
        {
            CompleteDeferral(ref finishDragDeferral);
            if (!ready) FinishDrag();
        }
    }

    private void FinishDrag()
    {
        dragging = false;
        if (disposed) return;
        interact();
        frame.DispatcherQueue.TryEnqueue(() =>
        {
            if (disposed) return;
            if (rebuildAfterDrag) BuildView(preserveScroll: true);
            else refreshViewport?.Invoke();
        });
    }

    private CancellationTokenSource BeginTransfer()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(transfersStopped.Token);
        timeout.CancelAfter(TransferTimeout);
        return timeout;
    }

    private void CancelTransfers()
    {
        // A native provider can still be waiting on our deferral while its
        // cancellation callback needs the same OLE connection.
        CompleteDeferral(ref finishDropDeferral);
        CompleteDeferral(ref finishDragDeferral);
        _ = CancelTransferOperationsAsync();
    }

    private async Task CancelTransferOperationsAsync()
    {
        try { await transfersStopped.CancelAsync(); }
        catch (AggregateException error) { App.LogWarning("FloatingShelf.CancelTransfer", error); }
        finally { transfersStopped.Dispose(); }
    }

    private static void CompleteDeferral(ref Action? completion)
    {
        var finish = completion;
        completion = null;
        try { finish?.Invoke(); }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        { App.LogWarning("FloatingShelf.CompleteDeferral", error); }
    }

    private void ShowTransferFeedback(string message)
    {
        if (disposed) return;
        reportFeedback(message);
    }
}
