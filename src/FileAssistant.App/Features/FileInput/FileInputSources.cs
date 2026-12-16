using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace FileAssistant.App.Features.FileInput;

/// <summary>Windows input adapters. File validation and metadata belong to IFileInputReader.</summary>
internal static class FileInputSources
{
    public static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        return (await picker.PickMultipleFilesAsync()).Select(file => file.Path).ToArray();
    }

    public static async Task<IReadOnlyList<string>> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder is null ? [] : [folder.Path];
    }

    public static bool CanRead(DataPackageView data) =>
        data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Text);

    public static async Task<IReadOnlyList<string>> ReadAsync(DataPackageView data, CancellationToken token = default)
    {
        var paths = await ReadPathsAsync(data, token);
        return paths as IReadOnlyList<string> ?? paths.ToArray();
    }

    public static async Task<IEnumerable<string>> ReadPathsAsync(DataPackageView data, CancellationToken token = default)
    {
        if (data.Contains(StandardDataFormats.StorageItems))
            return (await data.GetStorageItemsAsync().AsTask(token)).Select(item =>
                string.IsNullOrWhiteSpace(item.Path) ? $"<无本地路径：{item.Name}>" : item.Path);
        if (data.Contains(StandardDataFormats.Text))
            return (await data.GetTextAsync().AsTask(token)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [];
    }
}
